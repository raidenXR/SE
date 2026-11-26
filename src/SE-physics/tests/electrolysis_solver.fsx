module Electrolysis

open System

// SI units throughout: m, s, V, A, mol/m^3.
let faraday = 96485.0
let thermalV = 8.31446261815324 * 298.0 / faraday
let private charge = [| 0.0; 0.0; -1.0; 1.0 |] // H2, O2, OH-, Na+
let private diffusivity = [| 4.5e-9; 2.0e-9; 5.3e-9; 1.33e-9 |]

type Surface = Anode | Cathode
type Electrode = { SolidV: float; EquilibriumV: float; ExchangeCurrent: float }
type Boundary = { Cell: int; Area: float; Surface: Surface; Electrode: Electrode }

[<Struct>]
type Face = { P: int; Q: int; Area: float; Distance: float }

type Grid =
    { Centers: (float * float * float)[]
      Faces: Face[]
      Boundaries: Boundary[]
      Volume: float }

let cylinder (xmin, ymin, zmin) (xmax, ymax, zmax) (nx, ny, nz) anode cathode =
    if nx < 2 || ny < 2 || nz < 2 || xmax <= xmin || ymax <= ymin || zmax <= zmin then
        invalidArg "grid" "Expected positive cylinder dimensions and at least two cells per axis."

    let dx = (xmax - xmin) / float nx
    let dy = (ymax - ymin) / float ny
    let dz = (zmax - zmin) / float nz
    let index = Array3D.create nx ny nz -1
    let centers = ResizeArray<_>()
    let faces = ResizeArray<Face>()
    let boundaries = ResizeArray<Boundary>()

    for i in 0 .. nx - 1 do
        for k in 0 .. nz - 1 do
            let x = (float i + 0.5) / float nx
            let z = (float k + 0.5) / float nz

            if (x - 0.5)**2.0 + (z - 0.5)**2.0 <= 0.25 then
                for j in 0 .. ny - 1 do
                    let p = centers.Count
                    index[i,j,k] <- p
                    centers.Add(
                        xmin + (float i + 0.5)*dx,
                        ymin + (float j + 0.5)*dy,
                        zmin + (float k + 0.5)*dz)

                    let add q area distance =
                        if q >= 0 then
                            faces.Add { P = q; Q = p; Area = area; Distance = distance }

                    if i > 0 then add index[i-1,j,k] (dy*dz) dx
                    if j > 0 then add index[i,j-1,k] (dx*dz) dy
                    if k > 0 then add index[i,j,k-1] (dx*dy) dz

                    if j = 0 then
                        boundaries.Add { Cell = p; Area = dx*dz; Surface = Cathode; Electrode = cathode }

                    if j = ny-1 then
                        boundaries.Add { Cell = p; Area = dx*dz; Surface = Anode; Electrode = anode }

    // Missing faces at the cylinder wall carry zero species flux and zero current.
    { Centers = centers.ToArray()
      Faces = faces.ToArray()
      Boundaries = boundaries.ToArray()
      Volume = dx*dy*dz }

type State = { C: float[][]; Phi: float[]; Time: float }

let initial grid =
    let phi0 =
        grid.Boundaries
        |> Array.averageBy (fun b -> b.Electrode.SolidV - b.Electrode.EquilibriumV)

    { C = Array.init grid.Centers.Length (fun _ -> [| 0.0; 0.0; 500.0; 500.0 |])
      Phi = Array.create grid.Centers.Length phi0
      Time = 0.0 }

let private boundaryCurrent (c: float[][]) (phi: float[]) (b: Boundary) =
    let e = b.Electrode
    let eq = e.EquilibriumV - thermalV * log (c[b.Cell][2] / 500.0)
    // Approximate interfacial electrolyte potential by the adjacent cell-center value.
    let eta = (e.SolidV - eq) - phi[b.Cell]
    // At equilibrium, subtraction roundoff must not consume an absent product.
    let x = if abs eta < 1e-14 then 0.0 else eta / (2.0 * thermalV)
    2.0 * e.ExchangeCurrent * sinh x, e.ExchangeCurrent / thermalV * cosh x

let private dot (x: float[]) (y: float[]) =
    let mutable sum = 0.0
    for p in 0 .. x.Length - 1 do
        sum <- sum + x[p] * y[p]
    sum

let private maxAbs a =
    let mutable norm = 0.0
    for x in a do
        norm <- max norm (if Double.IsFinite x then abs x else infinity)
    norm

let private solvePotential grid (state: State) =
    let c = state.C
    let diff, conductance =
        grid.Faces
        |> Array.map (fun f ->
            let rate s = diffusivity[s] * f.Area / f.Distance
            let d s = rate s * (c[f.P][s] - c[f.Q][s])
            let g s = rate s * (c[f.P][s] + c[f.Q][s]) / 2.0
            faraday * (d 3 - d 2), faraday / thermalV * (g 3 + g 2))
        |> Array.unzip

    let boundarySlope = Array.zeroCreate c.Length
    let rates = Array.zeroCreate grid.Boundaries.Length

    let residual (phi: float[]) =
        let r = Array.zeroCreate c.Length
        System.Array.Clear boundarySlope

        for i in 0 .. grid.Faces.Length - 1 do
            let f = grid.Faces[i]
            let current = diff[i] + conductance[i] * (phi[f.P] - phi[f.Q])
            r[f.P] <- r[f.P] + current
            r[f.Q] <- r[f.Q] - current

        for i in 0 .. grid.Boundaries.Length - 1 do
            let b = grid.Boundaries[i]
            let j, slope = boundaryCurrent c phi b
            rates[i] <- b.Area * j
            r[b.Cell] <- r[b.Cell] - rates[i]
            boundarySlope[b.Cell] <- boundarySlope[b.Cell] + b.Area * slope

        r

    let linearStep (r: float[]) tolerance =
        let diagonal = Array.copy boundarySlope
        for i in 0 .. grid.Faces.Length - 1 do
            let f = grid.Faces[i]
            diagonal[f.P] <- diagonal[f.P] + conductance[i]
            diagonal[f.Q] <- diagonal[f.Q] + conductance[i]

        let x = Array.zeroCreate c.Length
        let v = Array.zeroCreate c.Length
        let rem = Array.map (~-) r
        let z = Array.mapi (fun p a -> a / diagonal[p]) rem
        let d = Array.copy z
        let mutable rz = dot rem z
        let mutable iter = 0

        while maxAbs rem > tolerance && iter < 2000 do
            for p in 0 .. v.Length - 1 do
                v[p] <- boundarySlope[p] * d[p]

            for i in 0 .. grid.Faces.Length - 1 do
                let f = grid.Faces[i]
                let j = conductance[i] * (d[f.P] - d[f.Q])
                v[f.P] <- v[f.P] + j
                v[f.Q] <- v[f.Q] - j

            let alpha = rz / dot d v
            for p in 0 .. x.Length - 1 do
                x[p] <- x[p] + alpha * d[p]
                rem[p] <- rem[p] - alpha * v[p]
                z[p] <- rem[p] / diagonal[p]

            let nextRz = dot rem z
            let beta = nextRz / rz
            for p in 0 .. x.Length - 1 do
                d[p] <- z[p] + beta * d[p]
            rz <- nextRz
            iter <- iter + 1

        if not (maxAbs rem <= tolerance) then
            failwith "Electrolyte potential: linear solve did not converge."
        x

    let tolerance = 1e-8 * (grid.Boundaries |> Array.minBy _.Area).Area
    let mutable phi = state.Phi
    let mutable r = residual phi
    let mutable iter = 0

    while maxAbs r > tolerance && iter < 40 do
        let delta = linearStep r (max (0.1*tolerance) (0.01 * maxAbs r))
        let mutable scale = 1.0
        let candidate () = Array.map2 (fun p d -> p + scale*d) phi delta
        let mutable nextPhi = candidate ()
        let mutable nextR = residual nextPhi

        while not (maxAbs nextR < maxAbs r) && scale > 1e-6 do
            scale <- scale / 2.0
            nextPhi <- candidate ()
            nextR <- residual nextPhi

        if not (maxAbs nextR < maxAbs r) then
            failwith "Electrolyte potential: Newton step did not reduce the current residual."

        phi <- nextPhi
        r <- nextR
        iter <- iter + 1

    if not (maxAbs r <= tolerance) then
        failwith "Electrolyte potential: charge balance did not converge."

    phi, rates

type Fluxes =
    { Interior: float[][]
      Boundary: float[][]
      AnodeCurrent: float
      CathodeCurrent: float }

let private fluxes grid (c: float[][]) (phi: float[]) (currents: float[]) =
    let interior =
        grid.Faces
        |> Array.map (fun f ->
            Array.init 4 (fun s ->
                let psi = charge[s] * (phi[f.Q] - phi[f.P]) / thermalV
                if abs psi > 2.0 then
                    failwith "Migration exceeds the centered flux limit; refine the transport grid."

                f.Area * diffusivity[s] / f.Distance *
                    ((1.0 - psi/2.0)*c[f.P][s] - (1.0 + psi/2.0)*c[f.Q][s])))

    let boundary =
        grid.Boundaries
        |> Array.mapi (fun i b ->
            let j = currents[i] / faraday
            // Outward from electrolyte; j is positive for oxidation at either electrode.
            match b.Surface with
            | Anode -> [| 0.0; -j/4.0; j; 0.0 |]
            | Cathode -> [| j/2.0; 0.0; j; 0.0 |])

    let total surface =
        grid.Boundaries
        |> Array.mapi (fun i b -> if b.Surface = surface then currents[i] else 0.0)
        |> Array.sum

    { Interior = interior
      Boundary = boundary
      AnodeCurrent = total Anode
      CathodeCurrent = total Cathode }

let solve grid state =
    let phi, currents = solvePotential grid state
    { state with Phi = phi }, fluxes grid state.C phi currents

let advance grid maxDt state =
    if not (Double.IsFinite maxDt && maxDt > 0.0) then
        invalidArg "maxDt" "Time step must be positive and finite."

    let state, flux = solve grid state
    let net = Array.init state.C.Length (fun _ -> Array.zeroCreate 4)
    let mutable dt = maxDt

    // Bound the outgoing centered coefficients by twice the diffusion coefficients.
    let outgoing = Array.zeroCreate state.C.Length
    for i in 0 .. grid.Faces.Length - 1 do
        let f = grid.Faces[i]
        outgoing[f.P] <- outgoing[f.P] + f.Area / f.Distance
        outgoing[f.Q] <- outgoing[f.Q] + f.Area / f.Distance
        for s in 0 .. 3 do
            net[f.P][s] <- net[f.P][s] + flux.Interior[i][s]
            net[f.Q][s] <- net[f.Q][s] - flux.Interior[i][s]

    dt <- min dt (0.4 * grid.Volume / ((Array.max diffusivity) * Array.max outgoing))

    for i in 0 .. grid.Boundaries.Length - 1 do
        let p = grid.Boundaries[i].Cell
        for s in 0 .. 3 do
            let rate = flux.Boundary[i][s]
            net[p][s] <- net[p][s] + rate
            if rate > 0.0 then
                dt <- min dt (0.1 * grid.Volume * state.C[p][s] / rate)

    if state.Time + dt <= state.Time then
        failwith "Electrode consumes a depleted species; check the applied voltage and assumed reference activities."

    let c =
        state.C
        |> Array.mapi (fun p row ->
            row |> Array.mapi (fun s a -> a - dt/grid.Volume * net[p][s]))

    if c |> Array.exists (Array.exists (fun a -> not (Double.IsFinite a) || a < 0.0)) then
        failwith "Transport produced an invalid concentration."

    solve grid { C = c; Phi = state.Phi; Time = state.Time + dt }

