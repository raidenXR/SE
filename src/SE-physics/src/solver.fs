namespace SE.Physics

open System
open System.Buffers
open System.Numerics
open System.Threading
open System.Runtime.InteropServices
open FSharp.Data.UnitSystems.SI.UnitSymbols

open SE.ECS
open SE.Spatial.OctreeFlatten

type [<Measure>] L

type [<Struct>] Phi = {phi:double<V>}
type [<Struct>] Di = {di:double<m^2/s>}
type [<Struct>] Electrode = | Anode | Cathode

type Ci = {c:double<mol/L>[]}
type Ri = {r:double<mol/(L s)>[]}

type SurfaceBubble = {
    Counts: int[]
    Gas: double<mol>[]
    Detached: double<mol>
}

type BubbleParameters ={
    Saturation: double<mol/m^3>
    NucleationIntensity: double<m^-2 s^-1>
    SeedRadius: double<m>
    GrowthCoefficient: double<m/s>
    DetachmentRadius: double<m>
    DetachmentRate: double<s^-1>
    Pressure: double<Pa>
    Temperature: double<K>
}

// Private scratch owner: slices must not leave the enclosing use scope.
type private PooledBuffer<'T>(length: int) =
    let pool = ArrayPool<'T>.Shared
    let buffer = pool.Rent length
    let mutable disposed = false

    do buffer.AsSpan(0, length).Clear()

    member this.Slice(offset, count) =
        if disposed then
            raise (ObjectDisposedException(nameof PooledBuffer))

        if offset < 0 || count < 0 || offset > length-count then
            invalidArg "count" "Slice exceeds the logical workspace."

        buffer.AsMemory(offset, count)

    interface IDisposable with
        member this.Dispose() =
            if not disposed then
                disposed <- true
                pool.Return(buffer, clearArray = true)

// type private LocalWorkspaces(length: int) =
//     let workers =
//         new ThreadLocal<PooledBuffer<double>>(
//             (fun () -> new PooledBuffer<double>(length)), true)
//     member _.Slice() = workers.Value.Slice(0, length)
//     interface IDisposable with
//         member _.Dispose() =
//             try
//                 for worker in workers.Values do
//                     (worker :> IDisposable).Dispose()
//             finally
//                 workers.Dispose()

type private LocalWorkspaces(length: int) =
    let workers =
        new ThreadLocal<PooledBuffer<float>>(
            (fun () -> new PooledBuffer<float>(length)), true)
    member _.Values = workers.Values
    member _.Get() = workers.Value
    member _.Slice() = workers.Value.Slice(0, length)
    interface IDisposable with
        member _.Dispose() =
            try
                for worker in workers.Values do
                    (worker :> IDisposable).Dispose()
            finally
                workers.Dispose()

type Settings = {
    geometryScale: double<m>
    T: double<K>
    P: double<Pa>
    z: int[]
    a: double[]
    cathodeMetalPotential: double<V>
    anodeMetalPotential: double<V>
    cathodeStandardPotential: double<V>
    anodeStandardPotential: double<V>
} with static member Default = {
        // geometryScale = 0.01<m>
        geometryScale = 1.0<m>
        T = 72.<K> + 273.15<K>
        P = 2.5* 101325.0<Pa>
        z = [| 0; 0; -1; 1; 0 |]
        cathodeMetalPotential = -1.85<V>
        anodeMetalPotential = 1.65<V>
        cathodeStandardPotential = -1.828<V>
        anodeStandardPotential = 1.401<V>
        a = [| 1.0; 1.0; 0.1; 0.1; 1.0 |]
    }

module Solver =
    let [<Literal>] cubicMetresPerLitre = 0.001<m^3/L>
    let [<Literal>] Species = 5
    let [<Literal>] F = 96485.33212<C/mol>
    let [<Literal>] R = 8.314462618<J/(mol K)>
    let [<Literal>] geometryScale = 0.01<m>

    let concentrationSI (c:double<mol/L>) = c / cubicMetresPerLitre

    let molarity (c:double<mol/m^3>) = c * cubicMetresPerLitre

    let H2, O2, OH, Kion, H2O = 0, 1, 2, 3, 4
    let z = [|0; 0; -1; 1; 0|]

    let mutable a = [| 1.0; 1.0; 0.1; 0.1; 1.0 |]
    let mutable T = 25.0<K> + 273.15<K>
    let mutable P = 1.0 * 101325.0<Pa>
    let mutable cathodeMetalPotential = -1.85<V>
    let mutable anodeMetalPotential = 1.65<V>
    let mutable cathodeStandardPotential = -1.828<V>
    let mutable anodeStandardPotential = 1.401<V>


    let bubbleBinUpper =
        [|2e-6; 4e-6; 8e-6; 16e-6; 32e-6; 64e-6; 128e-6; infinity|]

    let emptyBubble () = {
        Counts = Array.zeroCreate bubbleBinUpper.Length
        Gas = Array.zeroCreate bubbleBinUpper.Length
        Detached = 0.0<mol>
    }

    let hydrogenBubbles = {
        Saturation = 0.78<mol/m^3>
        NucleationIntensity = 10000.0<m^-2 s^-1>
        SeedRadius = 1e-6<m>
        GrowthCoefficient = 1e-5<m/s>
        DetachmentRadius = 0.0001<m>
        DetachmentRate = 5.0<s^-1>
        Pressure = 101325.0<Pa>
        Temperature = T
    }

    let oxygenBubbles =
        { hydrogenBubbles with Saturation = 1.3<mol/m^3> }


    let cast_double<'T when 'T:struct and 'T:(new: unit -> 'T) and 'T:>ValueType> (values:Span<'T>) =
        MemoryMarshal.Cast<'T, double> values


    let tree_query (tree:Octree<Entity>) =
        let mutable a = UInt32.MaxValue
        let mutable b = UInt32.MinValue

        for u in tree.Nodes do
            if u.flag = Flag.Leaf then
                a <- min a !!u
                b <- max b !!u

        struct(a,b)

    let example () =
        let diffusivity = cast_double (Components.range<Di> 10u 100u)
        ()
        

    let inline private finite x = Double.IsFinite(double x)

    let inline private coordinate (p:Vector3) = function
        | 0 -> p.X
        | 1 -> p.Y
        | 2 -> p.Z
        | _ -> p.Z

    /// volume of octree leaf bounding box scaled as <m>
    let inline cellVolume (u: Node<Entity>) =
        let d = u.v_max - u.v_min
        double d.X * geometryScale *
        double d.Y * geometryScale *
        double d.Z * geometryScale

    /// volume of octree leaf bounding box scaled as <L>
    let inline cellLitres (u:Node<Entity>) =
        cellVolume u / cubicMetresPerLitre

    /// checks whether entity e is Electrode of kind: Anode | Cathode
    let isElectrode kind e =
        match tryGet<Electrode> e with
        | ValueSome v -> v = kind
        | ValueNone -> false


    /// if octree leaf has Electrode component
    /// it returns the area <m^2> from the bounding volume
    let electrodeArea (u: Node<Entity>) =
        if has<Electrode> !!u then
            let d = u.v_max - u.v_min
            double d.X * geometryScale * double d.Y * geometryScale
        else
            0.0<m^2>

    /// For each leaf's positive face, descend only branches intersecting that face.
    /// Each actual shared patch is visited once, even at unbalanced coarse/fine faces.
    /// Callback arguments: source index, neighbor index, patch area and half-distances (SI).
    let private visitFaces (iterate: (Octree<Entity> -> int -> unit) -> unit)
                           (action: int -> int -> float -> float -> float -> unit) =
        iterate (fun t ni ->
            let u = t[ni]

            for axis in 0..2 do
                let plane = coordinate u.v_max axis
                let b, c = (axis + 1) % 3, (axis + 2) % 3
                let overlap dim (q: Node<Entity>) =
                    min (coordinate u.v_max dim) (coordinate q.v_max dim) - max (coordinate u.v_min dim) (coordinate q.v_min dim)

                let rec descend (j: int) =
                    let q = t[j]
                    if q.flag <> Flag.Empty && coordinate q.v_min axis <= plane && plane < coordinate q.v_max axis && overlap b q > 0.0f && overlap c q > 0.0f then
                        match q.flag with
                        | Flag.Node ->
                            for k in q.children..q.children+7 do
                                descend k

                        | Flag.Leaf when coordinate q.v_min axis = plane ->
                            let scale = float geometryScale
                            let area = float (overlap b q) * float (overlap c q) * scale * scale
                            let hp = float (coordinate (u.v_max-u.v_min) axis) * scale / 2.0
                            let hq = float (coordinate (q.v_max-q.v_min) axis) * scale / 2.0

                            action ni j area hp hq

                        | Flag.Leaf -> ()

                        | _ -> failwith "Invalid octree flag."
                descend 0
        )

    let visitFacePatches (tree: Octree<Entity>) (action: int -> int -> float -> float -> float -> unit) =
        visitFaces tree.Iter action

    /// gets the radius od a bubble
    let private radius (p: BubbleParameters) (amount: double<mol>) =
        let volume = float (amount * R * p.Temperature / p.Pressure)
        Math.Cbrt(3.0 * volume / (2.0 * Math.PI)) * 1.0<m>

    let private binIndex (r: double<m>) =
        bubbleBinUpper |> Array.findIndex (fun upper -> float r < upper)

    let private validateBubble (state: SurfaceBubble) =
        if state.Counts.Length <> bubbleBinUpper.Length || state.Gas.Length <> bubbleBinUpper.Length || not (finite state.Detached) || state.Detached < 0.0<mol> then
            failwith "Invalid bubble population."

        for i in 0..bubbleBinUpper.Length-1 do
            let count, gas = state.Counts[i], state.Gas[i]

            if count < 0 || not (finite gas) || gas < 0.0<mol> ||
               (count = 0 && gas <> 0.0<mol>) ||
               (count > 0 && gas <= 0.0<mol>) then
                failwith "Invalid bubble population bin."

    /// computes the percentage of the electrode cell surface that is covered with bubbles
    let surfaceCoverage (u: Node<Entity>) =
        match tryGet<Electrode> !!u, tryGet<SurfaceBubble> !!u with
        | ValueSome v, ValueSome state ->
            let area =
                let d = u.v_max - u.v_min
                double d.X * geometryScale * double d.Y * geometryScale

            validateBubble state

            let mutable footprint = 0.0<m^2>
            for i in 0..state.Counts.Length-1 do
                let count = state.Counts[i]
                if count > 0 then
                    let bubble = if v.IsCathode then hydrogenBubbles else oxygenBubbles
                    let r = radius bubble (state.Gas[i] / float count)
                    footprint <- footprint + float count * Math.PI * r*r
            // Poisson Boolean coverage closure; individual positions are not tracked.
            1.0 - exp(-float (footprint / area))

        | ValueNone, _ -> 0.0

        | ValueSome v, ValueNone ->
            failwith "Electrode entity requires SurfaceBubble."


    let CalculateOverpotential (electrodes:Components<Electrode>) (u: Node<Entity>) (metal: double<V>) (electrolyte: double<V>) (standard: double<V>) aH2 aO2 aOH aH2O (temperature: double<K>) =
        match electrodes[!!u] with
        | Cathode ->
            let oh = log aOH
            let water = log aH2O
            let electrons = 2.0
            let logQ = log aH2 + 2.0*oh - 2.0*water
            metal - electrolyte - (standard - R*temperature/(electrons*F)*logQ)

        | Anode ->
            let oh = log aOH
            let water = log aH2O
            let electrons = 4.0
            let logQ = 4.0*oh - log aO2 - 2.0*water
            metal - electrolyte - (standard - R*temperature/(electrons*F)*logQ)


    /// j is per TOTAL geometric electrode area, with the bubble-covered part inactive.
    /// Coverage stays fixed throughout each Newton solve.
    let electrodeCurrent (electrodes:Components<Electrode>) (u: Node<Entity>) (potential: double<V>) aH2 aO2 aOH aH2O =
        match electrodes[!!u] with
        | Cathode ->
            let metal = cathodeMetalPotential
            let standard = cathodeStandardPotential
            let eta = CalculateOverpotential electrodes u metal potential standard aH2 aO2 aOH aH2O T
            let betaA, betaC = 0.5, 0.5
            let j0 = 0.003<A/m^2>
            let x = F*eta/(R*T)
            let forward, backward = exp(betaA*x), exp(-betaC*x)
            let freeFraction = 1.0 - surfaceCoverage u
            struct (
                freeFraction*j0*(forward-backward),
                freeFraction*j0*F/(R*T)*(betaA*forward+betaC*backward))

        | Anode ->
            let metal = anodeMetalPotential
            let standard = anodeStandardPotential
            let eta = CalculateOverpotential electrodes u metal potential standard aH2 aO2 aOH aH2O T
            let betaA, betaC = 0.5, 0.5
            let j0 = 0.003<A/m^2>
            let x = F*eta/(R*T)
            let forward, backward = exp(betaA*x), exp(-betaC*x)
            let freeFraction = 1.0 - surfaceCoverage u
            struct (
                freeFraction*j0*(forward-backward),
                freeFraction*j0*F/(R*T)*(betaA*forward+betaC*backward))


    /// sets the valus of the reaction rates on ECS components
    let reactionRates (u: Node<Entity>) (j: double<A/m^2>) =
        if not (finite j) then
            invalidArg "j" "Current density is not finite."

        let rates = (get<Ri> !!u).r
        if rates.Length <> Species then
            failwith $"Expected {Species} reaction-rate entries."

        Array.Fill(rates, 0.0<mol/(L s)>)

        // j already includes coverage; do not reduce the area again.
        match tryGet<Electrode> !!u with
        | ValueSome Cathode ->
            let q = j * electrodeArea u / (F * cellLitres u)
            rates[H2] <- -q/2.0
            rates[OH] <- -q
            rates[H2O] <- q

        | ValueSome Anode ->
            let q = j * electrodeArea u / (F * cellLitres u)
            rates[O2] <- q/4.0
            rates[OH] <- -q
            rates[H2O] <- q/2.0

        | ValueNone -> ()


    /// sets the valus of the reaction rates on ECS components
    let updateReactionRates (u: Node<Entity>) =
        let electrodes = Components.get<Electrode>()
        let j =
            if electrodes.Contains !!u then
                let struct (j, _) =
                    electrodeCurrent electrodes u (get<Phi> !!u).phi a[H2] a[O2] a[OH] a[H2O]
                j
            else
                0.0<A/m^2>
        reactionRates u j

    /// logical validate on the components values - state
    let validateState (tree: Octree<Entity>) =
        let mutable anodes, cathodes = 0, 0
        // let entities = Collections.Generic.HashSet<Entity>()
        tree.Iter (fun t ni ->
            let u = t[ni]
            // if not (entities.Add u.value) then failwith "Leaves must have distinct entities."
            let size = u.v_max-u.v_min
            let amounts = (get<Ci> !!u).c

            if not (finite size.X && finite size.Y && finite size.Z) || size.X <= 0.0f || size.Y <= 0.0f || size.Z <= 0.0f then
                failwith "Invalid leaf geometry."

            if amounts.Length <> Species || (amounts |> Array.exists (fun x -> not (finite x) || x < 0.0<mol/L>)) || amounts[OH] <= 0.0<mol/L> || amounts[Kion] <= 0.0<mol/L> then
                failwith "Invalid concentration; OH- and K+ must remain positive."

            if not (finite (get<Phi> !!u).phi && finite (get<Di> !!u).di) || (get<Di> !!u).di <= 0.0<m^2/s> then
                failwith "Expected finite potential and positive diffusion coefficient."

            // Do not infer the electrode face from Bounds.Boundary on an adaptive tree.
            match tryGet<Electrode> !!u with
            | ValueSome Anode ->
                // if u.v_min.Z <> tree.Root.v_min.Z then failwith "Anode must contact zmin."
                anodes <- anodes+1
                surfaceCoverage u |> ignore

            | ValueSome Cathode -> 
                // if u.v_max.Z <> tree.Root.v_max.Z then failwith "Cathode must contact zmax."
                cathodes <- cathodes+1
                surfaceCoverage u |> ignore

            | ValueNone -> ()
        )

        if anodes = 0 || cathodes = 0 then
            failwith "Both electrodes must be present."


    /// Two-point normal-flux approximation. Coarse/fine tangential offsets are not reconstructed.
    let private patchCoefficients (tree: Octree<Entity>) (i: int) (j: int) area hp hq =
        let p = tree[i]
        let q = tree[j]
        let dp = float (get<Di> !!p).di
        let dq = float (get<Di> !!q).di
        let coefficient = area / (hp/dp + hq/dq)
        let pc = (get<Ci> !!p).c
        let qc = (get<Ci> !!q).c
        let cpK = float (concentrationSI pc[Kion])
        let cqK = float (concentrationSI qc[Kion])
        let cpOH = float (concentrationSI pc[OH])
        let cqOH = float (concentrationSI qc[OH])
        let atFaceK = (hq*cpK+hp*cqK)/(hp+hq)
        let atFaceOH = (hq*cpOH+hp*cqOH)/(hp+hq)
        let diffusion =
            float F * coefficient * (cpK-cqK-cpOH+cqOH)
        let conductance =
            float (F*F/(R*T)) * coefficient * (atFaceK+atFaceOH)
        struct (coefficient, diffusion, conductance)

    let private assembleFaces (workers: LocalWorkspaces)
                              (tree: Octree<Entity>)
                              (targets: Memory<float>[])
                              (action: Memory<float> -> int -> int -> float -> float -> float -> unit) =
        let count = tree.Capacity
        let length = Checked.(*) count targets.Length
        visitFaces (tree.IterParallel 4) (fun i j area hp hq ->
            let scratch = workers.Get().Slice(0, length)
            action scratch i j area hp hq)
        for worker in workers.Values do
            let values = worker.Slice(0, length)
            for slot in 0 .. targets.Length-1 do
                let target = targets[slot]
                for i in 0 .. count-1 do
                    target.Span[i] <- target.Span[i]+values.Span[slot*count+i]
            values.Span.Clear()


    /// This function solves for the node potentials phi so that the assembled current residual is near zero.
    /// It combines a nonlinear Newton-style iteration with preconditioned conjugate gradient (PCG) for each
    /// linearized correction, then uses a backtracking line search to keep each update from making the
    /// residual worse.
    let SolvePotential (tree: Octree<Entity>) =
        validateState tree

        let potentials = Components.get<Phi>()
        let electrodes = Components.get<Electrode>()
        let count = tree.Capacity
        use workspace = new PooledBuffer<double>(Checked.(*) count 13)
        use faceWorkers = new LocalWorkspaces(Checked.(*) count 2)

        let slice slot = workspace.Slice(slot*count, count)

        let phi = slice 0
        let r, diagonal, slope = slice 1, slice 2, slice 3
        let correction, remaining = slice 4, slice 5
        let preconditioned, direction, product = slice 6, slice 7, slice 8
        let candidate = slice 9
        let trialResidual, trialDiagonal, trialSlope = slice 10, slice 11, slice 12
        let mutable areaSum, minArea = 0.0, infinity

        // computes area
        tree.Iter (fun t ni ->
            let u = t[ni]
            phi.Span[ni] <- float potentials[!!u].phi
            let area = float (electrodeArea u)

            if area > 0.0 then
                areaSum <- areaSum+area
                minArea <- min minArea area
        )

        // helper functions
        let faces targets action =
            assembleFaces faceWorkers tree targets (fun scratch i j area hp hq ->
                let struct (_, diffusion, conductance) =
                    patchCoefficients tree i j area hp hq
                action scratch i j diffusion conductance)

        let norm (values: Memory<float>) =
            let mutable result = 0.0
            tree.Iter (fun _ ni ->
                let x = values.Span[ni]
                result <- max result (if Double.IsFinite x then abs x else infinity)
            )
            result

        let dot (x: Memory<float>) (y: Memory<float>) =
            let mutable result = 0.0
            tree.Iter (fun _ i -> result <- result+x.Span[i]*y.Span[i])
            result

        let residual (p: Memory<float>) (r: Memory<float>) (diagonal: Memory<float>) (slope: Memory<float>) =
            r.Span.Clear()
            diagonal.Span.Clear()
            slope.Span.Clear()

            faces [|r; diagonal|] (fun scratch i j diffusion conductance ->
                let current = diffusion+conductance*(p.Span[i]-p.Span[j])
                scratch.Span[i] <- scratch.Span[i]+current
                scratch.Span[j] <- scratch.Span[j]-current
                scratch.Span[count+i] <- scratch.Span[count+i]+conductance
                scratch.Span[count+j] <- scratch.Span[count+j]+conductance
            )

            let mutable ia, ic = 0.0, 0.0
            tree.Iter (fun t ni ->
                let u = t[ni]
                let area = float (electrodeArea u)
                if area > 0.0 then
                    let struct (j, derivative) =
                        electrodeCurrent electrodes u (p.Span[ni]*1.0<V>) a[H2] a[O2] a[OH] a[H2O]
                    let current = area*float j
                    slope.Span[ni] <- area*float derivative
                    diagonal.Span[ni] <- diagonal.Span[ni]+slope.Span[ni]
                    r.Span[ni] <- r.Span[ni]-current
                    if isElectrode Anode !!u then ia <- ia+current else ic <- ic+current
            )
            ia, ic

        // Solver
        let tolerance = 1e-8*minArea
        let mutable converged = false
        let mutable iteration = 0
        let mutable ia, ic = 0.0, 0.0

        while not converged && iteration < 40 do
            let anode, cathode = residual phi r diagonal slope
            let error = norm r
            ia <- anode
            ic <- cathode
            converged <- error <= tolerance && abs(anode+cathode) <= 1e-8*areaSum

            if not converged then
                if not (Double.IsFinite error) then
                    failwith "Non-finite potential residual."

                correction.Span.Clear()

                // SE's ECS component lookup has a mutable shared cache. Only
                // workspace-only operations may run in parallel.
                tree.Iter (fun _ ni ->
                    if not (Double.IsFinite diagonal.Span[ni]) || diagonal.Span[ni] <= 0.0 then
                        failwith "Singular potential equation.")

                tree.Iter (fun _ ni ->
                    remaining.Span[ni] <- -r.Span[ni]
                    preconditioned.Span[ni] <- remaining.Span[ni] / diagonal.Span[ni]
                    direction.Span[ni] <- preconditioned.Span[ni]
                )

                let mutable rz = dot remaining preconditioned
                let mutable linearIteration = 0
                let linearTolerance = max (0.01*error) (0.01*tolerance)

                while norm remaining > linearTolerance && linearIteration < 2000 do
                    tree.IterParallel 4 (fun _ ni -> product.Span[ni] <- slope.Span[ni]*direction.Span[ni])

                    faces [|product|] (fun scratch i j _ g ->
                        let current = g*(direction.Span[i]-direction.Span[j])
                        scratch.Span[i] <- scratch.Span[i]+current
                        scratch.Span[j] <- scratch.Span[j]-current
                    )
                    let denominator = dot direction product

                    if not (Double.IsFinite denominator) || denominator <= 0.0 then
                        failwith "Potential CG breakdown."

                    let alpha = rz/denominator
                    tree.IterParallel 4 (fun _ ni ->
                        correction.Span[ni] <- correction.Span[ni] + alpha * direction.Span[ni]
                        remaining.Span[ni] <- remaining.Span[ni] - alpha * product.Span[ni]
                        preconditioned.Span[ni] <- remaining.Span[ni] / diagonal.Span[ni]
                    )

                    let nextRz = dot remaining preconditioned
                    let beta = nextRz/rz
                    tree.IterParallel 4 (fun _ ni -> direction.Span[ni] <- preconditioned.Span[ni]+beta*direction.Span[ni])
                    rz <- nextRz
                    linearIteration <- linearIteration+1

                if norm remaining > linearTolerance then
                    failwith "Potential linear solve did not converge."

                let mutable damping = 1.0
                let mutable accepted = false
                while not accepted && damping >= 1e-6 do
                    tree.IterParallel 4 (fun _ ni -> candidate.Span[ni] <- phi.Span[ni] + damping * correction.Span[ni])
                    residual candidate trialResidual trialDiagonal trialSlope |> ignore

                    if norm trialResidual < error then
                        candidate.Span.CopyTo(phi.Span)
                        accepted <- true
                    else
                        damping <- damping/2.0

                if not accepted then
                    failwith "Potential line search failed."

            iteration <- iteration+1

        if not converged then
            failwith "Potential solve did not converge."

        tree.IterParallel 4 (fun t ni -> potentials[!!t[ni]] <- {phi = phi.Span[ni]*1.0<V>})
        ia*1.0<A>, ic*1.0<A>


    /// It requires that both trees have identical topology
    /// updates the concentration of species and the electrodes surface coverage from bubbles
    let Step (dt: double<s>) (temperature: double<K>) updateRates (tree: Octree<Entity>) (next: Octree<Entity>) =
        if not (finite dt) || dt <= 0.0<s> then
            invalidArg "dt" "Expected positive finite time step."

        if temperature <> T then
            invalidArg "temperature" "Must match the potential/kinetics temperature."

        validateState tree

        let vectorLength = Checked.(*) tree.Capacity Species
        use workspace = new PooledBuffer<float>(Checked.(*) vectorLength 3)
        let net = workspace.Slice(0, vectorLength)
        let concentrations = workspace.Slice(vectorLength, vectorLength)
        let rates = workspace.Slice(2*vectorLength, vectorLength)
        let netBySpecies =
            Array.init Species (fun si ->
                net.Slice(si*tree.Capacity, tree.Capacity))
        use faceWorkers = new LocalWorkspaces(Checked.(*) tree.Capacity Species)
        use nonMonotone = new ThreadLocal<bool>((fun () -> false), true)

        assembleFaces faceWorkers tree netBySpecies (fun scratch i j area hp hq ->
            let p, q = tree[i], tree[j]
            let struct (k, _, _) =
                patchCoefficients tree i j area hp hq
            let pc = (get<Ci> !!p).c
            let qc = (get<Ci> !!q).c
            let cp si = float (concentrationSI pc[si])
            let cq si = float (concentrationSI qc[si])
            let potentialDifference = float ((get<Phi> !!q).phi - (get<Phi> !!p).phi)

            for si in 0 .. Species-1 do
                let psi = float z[si]*float (F/(R*T))*potentialDifference
                let fromP = 1.0-psi*hq/(hp+hq)
                let fromQ = 1.0+psi*hp/(hp+hq)

                if fromP < 0.0 || fromQ < 0.0 then
                    nonMonotone.Value <- true
                else
                    let rate = k*(fromP*cp si-fromQ*cq si)
                    let pi, qi = si*tree.Capacity+i, si*tree.Capacity+j
                    scratch.Span[pi] <- scratch.Span[pi]+rate
                    scratch.Span[qi] <- scratch.Span[qi]-rate
        )

        if nonMonotone.Values |> Seq.exists id then
            failwith "Centered migration is non-monotone; refine or use exponential fitting."

        tree.Iter (fun t ni ->
            let u = t[ni]
            updateRates u
            let amounts, sources = (get<Ci> !!u).c, (get<Ri> !!u).r

            for si in 0 .. Species-1 do
                let index = ni*Species+si
                concentrations.Span[index] <- float amounts[si]
                rates.Span[index] <- float sources[si]
        )

        tree.IterParallel 4 (fun t ni ->
            let litres = cellLitres t[ni]
            for si in 0 .. Species-1 do
                let index = ni*Species+si
                let outward = netBySpecies[si].Span[ni] * 1.0<mol/s>
                let amount = concentrations.Span[index]*1.0<mol/L> - dt * outward / litres + dt * rates.Span[index]*1.0<mol/(L s)>
                concentrations.Span[index] <- float amount
        )

        // Keep validation serial so failures retain their original exception type.
        tree.IterParallel 4 (fun _ ni ->
            for si in 0 .. Species-1 do
                let amount = concentrations.Span[ni*Species+si]*1.0<mol/L>

                if not (finite amount) || amount < 0.0<mol/L> then
                    failwith "Invalid updated concentration; reduce dt or check reaction depletion."
        )

        tree.IterParallel 4 (fun t ni ->
            let u, v = t[ni], next[ni]
            let dest = (get<Ci> !!v).c
            let cell = concentrations.Slice(ni*Species, Species)

            for si in 0 .. Species-1 do
                dest[si] <- cell.Span[si]*1.0<mol/L>

            let phis = Components.get<Phi>()
            phis[!!v] <- phis[!!u]

            if electrodeArea u > 0.0<m^2> then
                let bubbles = Components.get<SurfaceBubble>()
                let b = bubbles[!!u]
                let destinationBubble = bubbles[!!v]
                if destinationBubble.Counts.Length <> b.Counts.Length ||
                   destinationBubble.Gas.Length <> b.Gas.Length then
                    failwith "Destination bubble population has invalid bin counts."
                Array.Copy(b.Counts, destinationBubble.Counts, b.Counts.Length)
                Array.Copy(b.Gas, destinationBubble.Gas, b.Gas.Length)
                bubbles[!!v] <- { destinationBubble with Detached = b.Detached })


    /// Serial RNG traversal: Poisson area-based nucleation and independent detachment.
    /// It requires that both trees have identical topology
    let advanceBubbles (dt: double<s>) (source: Octree<Entity>) (destination: Octree<Entity>) =
        if not (finite dt) || dt <= 0.0<s> then
            invalidArg "dt" "Expected positive finite time step."

        let probability rate = 1.0-exp(-float (rate*dt))

        let bubbles = Components.get<SurfaceBubble>()
        use growthWorkspace = new LocalWorkspaces(bubbleBinUpper.Length)
        // let nextDouble () = lock rng (fun () -> rng.NextDouble())
        let nextDouble () = Random.Shared.NextDouble()
        let maxEvents = 1_000_000

        // Exponential waiting times sample an exact Poisson random count.
        let poisson mean =
            if not (Double.IsFinite mean) || mean < 0.0 || mean > float maxEvents then
                failwith "Nucleation event rate is too large for this implementation."

            let mutable time = 0.0
            let mutable count = 0
            let mutable running = mean > 0.0

            while running do
                time <- time - log(1.0-nextDouble())
                if time > mean then
                    running <- false
                else
                    count <- count+1
                    if count > maxEvents then
                        failwith "Too many nucleation events in one step."
            count

        let electrodes = Components.get<Electrode>()

        source.IterParallel 4 (fun t ni ->
            let u, v = t[ni], destination[ni]

            if electrodes.Contains !!u then
                let demand = growthWorkspace.Slice()
                let gas, p =
                    if electrodes[!!u].IsCathode then H2, hydrogenBubbles else O2, oxygenBubbles

                if not (finite p.Saturation && finite p.NucleationIntensity && finite p.SeedRadius && finite p.GrowthCoefficient &&
                        finite p.DetachmentRadius && finite p.DetachmentRate && finite p.Pressure &&
                        finite p.Temperature) ||
                        p.Saturation < 0.0<mol/m^3> || p.NucleationIntensity < 0.0<m^-2 s^-1> ||
                        p.SeedRadius <= 0.0<m> ||
                        p.GrowthCoefficient < 0.0<m/s> || p.DetachmentRate < 0.0<s^-1> ||
                        p.DetachmentRadius <= 0.0<m> || p.Pressure <= 0.0<Pa> || p.Temperature <= 0.0<K> then
                    failwith "Invalid bubble parameters."

                surfaceCoverage u |> ignore

                let old = bubbles[!!u]
                let amounts = (get<Ci> !!v).c
                let dissolved = amounts[gas] * cellLitres u

                if not (finite dissolved) || dissolved < 0.0<mol> then
                    failwith "Invalid dissolved gas."

                let excess = max 0.0<mol> (dissolved-p.Saturation*cellVolume u)
                let seed = p.Pressure * ((2.0*Math.PI/3.0)*p.SeedRadius*p.SeedRadius*p.SeedRadius) / (R*p.Temperature)

                if not (finite seed) || seed <= 0.0<mol> then
                    failwith "Invalid seed gas amount."

                let proposals =
                    if excess > 0.0<mol> then poisson (float (p.NucleationIntensity*electrodeArea u*dt)) else 0

                let affordable = min (float proposals) (floor (float (excess/seed)))
                let nucleated = int affordable
                let seedBin = binIndex p.SeedRadius

                if old.Counts[seedBin] > Int32.MaxValue-nucleated then
                    failwith "Bubble count overflow."

                let seedGas = float nucleated*seed
                let totalCount =
                    (old.Counts |> Array.sumBy int64) + int64 nucleated

                if totalCount > int64 maxEvents then
                    failwith "Bubble population too large for exact stochastic detachment."

                let remainingExcess = max 0.0<mol> (excess-seedGas)
                let supersaturation = remainingExcess / cellVolume u
                demand.Span.Clear()

                for b in 0 .. bubbleBinUpper.Length-1 do
                    let count =
                        old.Counts[b] + (if b = seedBin then nucleated else 0)
                    if count > 0 then
                        let gas =
                            old.Gas[b] + (if b = seedBin then seedGas else 0.0<mol>)
                        let r = radius p (gas/float count)
                        demand.Span[b] <- float (float count*2.0*Math.PI * r * r * p.GrowthCoefficient*supersaturation*dt)

                let mutable totalDemand = 0.0<mol>
                for b in 0 .. demand.Length-1 do
                    totalDemand <- totalDemand + demand.Span[b]*1.0<mol>

                if not (finite totalDemand) then
                    failwith "Non-finite bubble growth."

                let fraction =
                    if totalDemand > remainingExcess then float (remainingExcess/totalDemand) else 1.0

                let growth = fraction*totalDemand
                let destinationBubble = bubbles[!!v]
                if destinationBubble.Counts.Length <> bubbleBinUpper.Length ||
                   destinationBubble.Gas.Length <> bubbleBinUpper.Length then
                    failwith "Destination bubble population has invalid bin counts."
                Array.Clear(destinationBubble.Counts)
                Array.Clear(destinationBubble.Gas)
                let mutable detached = old.Detached

                for b in 0 .. bubbleBinUpper.Length-1 do
                    let count =
                        old.Counts[b] + (if b = seedBin then nucleated else 0)
                    if count > 0 then
                        let gas =
                            old.Gas[b] + (if b = seedBin then seedGas else 0.0<mol>)
                        let gasPerBubble =
                            (gas + fraction*demand.Span[b]*1.0<mol>) / float count
                        let mutable detachedCount = 0

                        if radius p gasPerBubble >= p.DetachmentRadius then
                            let chance = probability p.DetachmentRate
                            for _ in 1 .. count do
                                if nextDouble() < chance then
                                    detachedCount <- detachedCount+1

                        detached <- detached + float detachedCount*gasPerBubble

                        let remaining = count-detachedCount

                        if remaining > 0 then
                            let target = binIndex (radius p gasPerBubble)

                            if destinationBubble.Counts[target] > Int32.MaxValue-remaining then
                                failwith "Bubble count overflow."

                            destinationBubble.Counts[target] <- destinationBubble.Counts[target]+remaining
                            destinationBubble.Gas[target] <- destinationBubble.Gas[target]+float remaining*gasPerBubble

                amounts[gas] <- (dissolved-seedGas-growth) / cellLitres u
                bubbles[!!v] <- { destinationBubble with Detached = detached })

    // Returns moles: dissolved molarity is integrated over each cell's litres.
    // Includes detached gas, which is treated as removed/collected, not transported.
    let gasInventory si (tree: Octree<Entity>) =
        if si <> H2 && si <> O2 then
            invalidArg "si" "Expected H2 or O2."

        use totals = new ThreadLocal<float[]>((fun () -> Array.zeroCreate 3), true)
        tree.IterParallel 4 (fun t ni ->
            let u = t[ni]
            let local = totals.Value
            local[0] <- local[0]+float ((get<Ci> !!u).c[si]*cellLitres u)
            match tryGet<Electrode> !!u with
            | ValueNone -> ()
            | ValueSome electrode ->
                if (si = H2 && electrode.IsCathode) ||
                   (si = O2 && electrode.IsAnode) then
                    let b = get<SurfaceBubble> !!u
                    local[1] <- local[1]+float (Array.sum b.Gas)
                    local[2] <- local[2]+float b.Detached)
        let sum slot =
            totals.Values
            |> Seq.sumBy (fun local -> local[slot])
            |> (*) 1.0<mol>
        sum 0, sum 1, sum 2

    // Ideal-gas volume at 25 °C and 1 atm, expressed in litres.
    let normalGasVolume (amount: double<mol>) =
        if not (finite amount) then
            invalidArg "amount" "Gas amount must be finite."

        let normalTemperature = T
        let normalPressure = P

        amount * R * normalTemperature / normalPressure / cubicMetresPerLitre

    // // Run only after all geometry has been inserted. This creates fresh ECS
    // // state for the final leaves and validates the resulting topology.
    // let initializeTree (tree: Octree<Entity>) =
    //     tree.Iter(fun t ni ->
    //         let u = t[ni]
    //         let e =
    //             entity()
    //             |> set {phi = 0.0<V>}
    //             |> set {di = 1e-6<m^2/s>}
    //             |> set {c = [|0.0<mol/L>; 0.0<mol/L>; 0.1<mol/L>;
    //                          0.1<mol/L>; 55.5<mol/L>|]}
    //             |> set {r = Array.zeroCreate<double<mol/(L s)>> Species}
    //         if u.v_min.Z = tree.Root.v_min.Z then
    //             e |> set Anode |> set (emptyBubble ()) |> ignore
    //         if u.v_max.Z = tree.Root.v_max.Z then
    //             e |> set Cathode |> set (emptyBubble ()) |> ignore
    //         t[ni].value <- e)
    //     validateState tree

module Print =
    let superscript (value: int) =
        let digits = [| '⁰'; '¹'; '²'; '³'; '⁴'; '⁵'; '⁶'; '⁷'; '⁸'; '⁹' |]
        let text = string value

        text
        |> Seq.map (fun c ->
            if c = '-' then '⁻'
            else digits[int c - int '0'])
        |> Seq.toArray
        |> System.String

    let formatPower (value: float) =
        if value = 0.0 || not (Double.IsFinite value) then
            value.ToString("G6", Globalization.CultureInfo.InvariantCulture)
        else
            let exponent = int (floor (log10 (abs value)))
            let mantissa = value / 10.0 ** float exponent
            let formattedMantissa =
                mantissa.ToString("0.###", Globalization.CultureInfo.InvariantCulture)

            $"{formattedMantissa} × 10{superscript exponent}"


    let header (mesh:Octree<Entity>) (next:Octree<Entity>) =
        printfn "tree_t leaves: %d; tree_t+1 leaves: %d" (mesh.GetCount()) (next.GetCount())
        printfn "Gas amounts are in mol; H2 net volume is in litres at %g°C and %gatm." (Solver.T-273.15<K>) (Solver.P/101325.0<Pa>)
        printfn "%12s | %16s | %16s | %16s | %16s | %16s | %16s | %16s"
            "Time (min)" "H2 dissolved" "H2 attached" "H2 detached" "H2 total (mol)"
            "O2 attached" "O2 detached" "H2(gas) total L"
        printfn "%s" (String.replicate 145 "-")
