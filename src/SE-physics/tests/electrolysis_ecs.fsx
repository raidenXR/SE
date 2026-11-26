module ElectrolysisEcs

open System
open System.Numerics
open SE.ECS
open SE.Spatial.OctreeFlatten

// Concentrations are mol/m^3; geometry, time, potential and current use SI units.
[<Struct>]
type Cell = { Index: int; I: int; J: int; K: int; X: float; Y: float; Z: float }
[<Struct>]
type Phi = { P: float }
[<Struct>]
type CH2 = { C: float }
[<Struct>]
type CO2 = { C: float }
[<Struct>]
type COH = { C: float }
[<Struct>]
type CNa = { C: float }

type Surface = Anode | Cathode
type Electrode = { SolidV: float; EquilibriumV: float; ExchangeCurrent: float }
[<Struct>]
type Face = { P: Entity; Q: Entity; Area: float; Distance: float }
type Boundary = { Cell: Entity; Area: float; Surface: Surface; Electrode: Electrode }
type Simulation =
    { Cells: Entity[]; Faces: Entity[]; Boundaries: Entity[]; Volume: float
      mutable Time: float; mutable AnodeCurrent: float; mutable CathodeCurrent: float }

let faraday = 96485.0
let thermalV = 8.31446261815324 * 298.0 / faraday
let private charge = [| 0.0; 0.0; -1.0; 1.0 |]
let private diffusivity = [| 4.5e-9; 2.0e-9; 5.3e-9; 1.33e-9 |]

let create (xmin, ymin, zmin) (xmax, ymax, zmax) anode cathode =
    if xmax <= xmin || ymax <= ymin || zmax <= zmin then
        invalidArg "bounds" "Expected positive cylinder dimensions."

    // The octree has 32 leaves per root axis. Extending X/Z by half their
    // extent on both sides gives the original 16 x 32 x 16 transport grid.
    let nx, ny, nz = 16, 32, 16
    let dx = (xmax - xmin) / float nx
    let dy = (ymax - ymin) / float ny
    let dz = (zmax - zmin) / float nz
    let lo = Vector3(float32 (xmin - (xmax-xmin)/2.0), float32 ymin, float32 (zmin - (zmax-zmin)/2.0))
    let hi = Vector3(float32 (xmax + (xmax-xmin)/2.0), float32 ymax, float32 (zmax + (zmax-zmin)/2.0))
    // Insert retains full resolution. Put/ofStencil may collapse leaves.
    let tree = Octree<Entity>(16, 0, lo, hi)
    let cells = ResizeArray<Entity>()
    let faces = ResizeArray<Entity>()
    let boundaries = ResizeArray<Entity>()
    let phi0 = ((anode.SolidV - anode.EquilibriumV) + (cathode.SolidV - cathode.EquilibriumV)) / 2.0

    for i in 0 .. nx-1 do
        for k in 0 .. nz-1 do
            let x = (float i + 0.5) / float nx
            let z = (float k + 0.5) / float nz
            if (x-0.5)**2.0 + (z-0.5)**2.0 <= 0.25 then
                for j in 0 .. ny-1 do
                    let cell = { Index = cells.Count; I = i; J = j; K = k
                                 X = xmin + (float i + 0.5)*dx
                                 Y = ymin + (float j + 0.5)*dy
                                 Z = zmin + (float k + 0.5)*dz }
                    let p = Vector3(float32 cell.X, float32 cell.Y, float32 cell.Z)
                    tree.Insert p
                    let ni = tree.Traverse p
                    if tree[ni].value <> 0u then failwith "Octree cells overlap."
                    let e = entity() |> set cell |> set { Phi.P = phi0 }
                                     |> set { CH2.C = 0.0 } |> set { CO2.C = 0.0 }
                                     |> set { COH.C = 500.0 } |> set { CNa.C = 500.0 }
                    tree[ni].value <- e
                    cells.Add e

    if tree.GetCount() <> cells.Count then failwith "Octree resolution does not match the transport grid."
    let cellComponents = Components.get<Cell>()
    let addFace p q area distance =
        faces.Add(entity() |> set { Face.P = p; Q = q; Area = area; Distance = distance })
    let addBoundary e area surface electrode =
        boundaries.Add(entity() |> set { Boundary.Cell = e; Area = area; Surface = surface; Electrode = electrode })

    for e in cells do
        let c = cellComponents[e]
        let neighbor x y z area distance =
            let p = Vector3(float32 x, float32 y, float32 z)
            let ni = tree.Traverse p
            if ni >= 0 && tree[ni].flag = Flag.Leaf then
                let q = tree[ni].value
                if q = 0u then failwith "Octree leaf has no cell entity."
                addFace q e area distance
        if c.I > 0 then neighbor (c.X-dx) c.Y c.Z (dy*dz) dx
        if c.J > 0 then neighbor c.X (c.Y-dy) c.Z (dx*dz) dy
        if c.K > 0 then neighbor c.X c.Y (c.Z-dz) (dx*dy) dz
        if c.J = 0 then addBoundary e (dx*dz) Cathode cathode
        if c.J = ny-1 then addBoundary e (dx*dz) Anode anode

    let sim = { Cells = cells.ToArray(); Faces = faces.ToArray(); Boundaries = boundaries.ToArray()
                Volume = dx*dy*dz; Time = 0.0; AnodeCurrent = 0.0; CathodeCurrent = 0.0 }
    tree, sim

type private FaceData = { P: int; Q: int; Area: float; Distance: float }
type private BoundaryData = { Cell: int; Area: float; Surface: Surface; Electrode: Electrode }

let private dot (x: float[]) (y: float[]) =
    let mutable sum = 0.0
    for i in 0 .. x.Length-1 do sum <- sum + x[i]*y[i]
    sum

let private maxAbs (a: float[]) =
    let mutable norm = 0.0
    for x in a do norm <- max norm (if Double.IsFinite x then abs x else infinity)
    norm

let private boundaryCurrent (c: float[][]) (phi: float[]) (b: BoundaryData) =
    let e = b.Electrode
    let eq = e.EquilibriumV - thermalV * log (c[b.Cell][2] / 500.0)
    let eta = e.SolidV - eq - phi[b.Cell]
    let x = if abs eta < 1e-14 then 0.0 else eta / (2.0 * thermalV)
    2.0 * e.ExchangeCurrent * sinh x, e.ExchangeCurrent / thermalV * cosh x

let private solvePotential (faces: FaceData[]) (boundaries: BoundaryData[]) (c: float[][]) (initial: float[]) =
    let diff, conductance =
        faces |> Array.map (fun f ->
            let rate s = diffusivity[s] * f.Area / f.Distance
            let d s = rate s * (c[f.P][s] - c[f.Q][s])
            let g s = rate s * (c[f.P][s] + c[f.Q][s]) / 2.0
            faraday * (d 3 - d 2), faraday / thermalV * (g 3 + g 2)) |> Array.unzip
    let boundarySlope = Array.zeroCreate c.Length
    let rates = Array.zeroCreate boundaries.Length
    let residual (phi: float[]) =
        let r = Array.zeroCreate c.Length
        Array.Clear boundarySlope
        for i in 0 .. faces.Length-1 do
            let f = faces[i]
            let current = diff[i] + conductance[i] * (phi[f.P] - phi[f.Q])
            r[f.P] <- r[f.P] + current
            r[f.Q] <- r[f.Q] - current
        for i in 0 .. boundaries.Length-1 do
            let b = boundaries[i]
            let j, slope = boundaryCurrent c phi b
            rates[i] <- b.Area*j
            r[b.Cell] <- r[b.Cell] - rates[i]
            boundarySlope[b.Cell] <- boundarySlope[b.Cell] + b.Area*slope
        r
    let linearStep (r: float[]) tolerance =
        let diagonal = Array.copy boundarySlope
        for i in 0 .. faces.Length-1 do
            let f = faces[i]
            diagonal[f.P] <- diagonal[f.P] + conductance[i]
            diagonal[f.Q] <- diagonal[f.Q] + conductance[i]
        let x = Array.zeroCreate c.Length
        let v = Array.zeroCreate c.Length
        let rem = Array.map (~-) r
        let z = Array.mapi (fun p a -> a/diagonal[p]) rem
        let d = Array.copy z
        let mutable rz = dot rem z
        let mutable iter = 0
        while maxAbs rem > tolerance && iter < 2000 do
            for p in 0 .. v.Length-1 do v[p] <- boundarySlope[p]*d[p]
            for i in 0 .. faces.Length-1 do
                let f = faces[i]
                let j = conductance[i]*(d[f.P]-d[f.Q])
                v[f.P] <- v[f.P]+j
                v[f.Q] <- v[f.Q]-j
            let alpha = rz / dot d v
            for p in 0 .. x.Length-1 do
                x[p] <- x[p]+alpha*d[p]
                rem[p] <- rem[p]-alpha*v[p]
                z[p] <- rem[p]/diagonal[p]
            let nextRz = dot rem z
            let beta = nextRz/rz
            for p in 0 .. x.Length-1 do d[p] <- z[p]+beta*d[p]
            rz <- nextRz
            iter <- iter+1
        if not (maxAbs rem <= tolerance) then failwith "Electrolyte potential: linear solve did not converge."
        x
    let tolerance = 1e-8 * (boundaries |> Array.minBy _.Area).Area
    let mutable phi = initial
    let mutable r = residual phi
    let mutable iter = 0
    while maxAbs r > tolerance && iter < 40 do
        let delta = linearStep r (max (0.1*tolerance) (0.01*maxAbs r))
        let mutable scale = 1.0
        let candidate () = Array.map2 (fun p d -> p+scale*d) phi delta
        let mutable nextPhi = candidate()
        let mutable nextR = residual nextPhi
        while not (maxAbs nextR < maxAbs r) && scale > 1e-6 do
            scale <- scale/2.0
            nextPhi <- candidate()
            nextR <- residual nextPhi
        if not (maxAbs nextR < maxAbs r) then
            failwith "Electrolyte potential: Newton step did not reduce the current residual."
        phi <- nextPhi
        r <- nextR
        iter <- iter+1
    if not (maxAbs r <= tolerance) then failwith "Electrolyte potential: charge balance did not converge."
    phi, rates

let private fluxes (faces: FaceData[]) (boundaries: BoundaryData[]) (c: float[][]) (phi: float[]) (currents: float[]) =
    let interior =
        faces |> Array.map (fun f ->
            Array.init 4 (fun s ->
                let psi = charge[s]*(phi[f.Q]-phi[f.P])/thermalV
                if abs psi > 2.0 then failwith "Migration exceeds the centered flux limit; refine the transport grid."
                f.Area*diffusivity[s]/f.Distance *
                    ((1.0-psi/2.0)*c[f.P][s] - (1.0+psi/2.0)*c[f.Q][s])))
    let boundary =
        boundaries |> Array.mapi (fun i b ->
            let j = currents[i]/faraday
            match b.Surface with
            | Anode -> [| 0.0; -j/4.0; j; 0.0 |]
            | Cathode -> [| j/2.0; 0.0; j; 0.0 |])
    interior, boundary

// The component stores own the persistent state. Dense arrays below are only
// scratch vectors for the coupled Newton/CG solve and conservative face update.
let step (sim: Simulation) maxDt =
    if not (Double.IsFinite maxDt && maxDt > 0.0) then
        invalidArg "maxDt" "Time step must be positive and finite."
    let cells = Components.get<Cell>()
    let phis = Components.get<Phi>()
    let h2 = Components.get<CH2>()
    let o2 = Components.get<CO2>()
    let oh = Components.get<COH>()
    let na = Components.get<CNa>()
    let faceComponents = Components.get<Face>()
    let boundaryComponents = Components.get<Boundary>()
    let faces = sim.Faces |> Array.map (fun e ->
        let f = faceComponents[e]
        { FaceData.P = cells[f.P].Index; Q = cells[f.Q].Index; Area = f.Area; Distance = f.Distance })
    let boundaries = sim.Boundaries |> Array.map (fun e ->
        let b = boundaryComponents[e]
        { BoundaryData.Cell = cells[b.Cell].Index; Area = b.Area; Surface = b.Surface; Electrode = b.Electrode })
    let c = sim.Cells |> Array.map (fun e -> [| h2[e].C; o2[e].C; oh[e].C; na[e].C |])
    let initial = sim.Cells |> Array.map (fun e -> phis[e].P)
    let phi, currents = solvePotential faces boundaries c initial
    let interior, boundary = fluxes faces boundaries c phi currents
    let net = Array.init c.Length (fun _ -> Array.zeroCreate 4)
    let outgoing = Array.zeroCreate c.Length
    for i in 0 .. faces.Length-1 do
        let f = faces[i]
        outgoing[f.P] <- outgoing[f.P]+f.Area/f.Distance
        outgoing[f.Q] <- outgoing[f.Q]+f.Area/f.Distance
        for s in 0 .. 3 do
            net[f.P][s] <- net[f.P][s]+interior[i][s]
            net[f.Q][s] <- net[f.Q][s]-interior[i][s]
    let mutable dt = min maxDt (0.4*sim.Volume / (Array.max diffusivity * Array.max outgoing))
    for i in 0 .. boundaries.Length-1 do
        let p = boundaries[i].Cell
        for s in 0 .. 3 do
            let rate = boundary[i][s]
            net[p][s] <- net[p][s]+rate
            if rate > 0.0 then dt <- min dt (0.1*sim.Volume*c[p][s]/rate)
    if sim.Time+dt <= sim.Time then
        failwith "Electrode consumes a depleted species; check the applied voltage and assumed reference activities."
    let next = c |> Array.mapi (fun p row -> row |> Array.mapi (fun s a -> a-dt/sim.Volume*net[p][s]))
    if next |> Array.exists (Array.exists (fun a -> not (Double.IsFinite a) || a < 0.0)) then
        failwith "Transport produced an invalid concentration."
    let nextPhi, nextCurrents = solvePotential faces boundaries next phi
    // Evaluate the final fluxes too, including the migration-limit check.
    fluxes faces boundaries next nextPhi nextCurrents |> ignore
    for i in 0 .. sim.Cells.Length-1 do
        let e = sim.Cells[i]
        phis[e] <- { P = nextPhi[i] }
        h2[e] <- { CH2.C = next[i][0] }
        o2[e] <- { CO2.C = next[i][1] }
        oh[e] <- { COH.C = next[i][2] }
        na[e] <- { CNa.C = next[i][3] }
    sim.Time <- sim.Time+dt
    sim.AnodeCurrent <- boundaries |> Array.mapi (fun i b -> if b.Surface = Anode then nextCurrents[i] else 0.0) |> Array.sum
    sim.CathodeCurrent <- boundaries |> Array.mapi (fun i b -> if b.Surface = Cathode then nextCurrents[i] else 0.0) |> Array.sum

let initialize (sim: Simulation) =
    let cells = Components.get<Cell>()
    let phis = Components.get<Phi>()
    let faceComponents = Components.get<Face>()
    let boundaryComponents = Components.get<Boundary>()
    let faces = sim.Faces |> Array.map (fun e ->
        let f = faceComponents[e]
        { FaceData.P = cells[f.P].Index; Q = cells[f.Q].Index; Area = f.Area; Distance = f.Distance })
    let boundaries = sim.Boundaries |> Array.map (fun e ->
        let b = boundaryComponents[e]
        { BoundaryData.Cell = cells[b.Cell].Index; Area = b.Area; Surface = b.Surface; Electrode = b.Electrode })
    let c = Array.init sim.Cells.Length (fun _ -> [| 0.0; 0.0; 500.0; 500.0 |])
    let phi, currents = solvePotential faces boundaries c (sim.Cells |> Array.map (fun e -> phis[e].P))
    fluxes faces boundaries c phi currents |> ignore
    for i in 0 .. sim.Cells.Length-1 do phis[sim.Cells[i]] <- { P = phi[i] }
    sim.AnodeCurrent <- boundaries |> Array.mapi (fun i b -> if b.Surface = Anode then currents[i] else 0.0) |> Array.sum
    sim.CathodeCurrent <- boundaries |> Array.mapi (fun i b -> if b.Surface = Cathode then currents[i] else 0.0) |> Array.sum

    
