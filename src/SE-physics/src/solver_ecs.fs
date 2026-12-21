namespace SE.Physics.ECS

open System
open System.Diagnostics
open System.Buffers
open System.Numerics
open System.Threading
open System.Runtime.InteropServices
open System.Runtime.CompilerServices
open System.Threading.Tasks
open FSharp.Data.UnitSystems.SI.UnitSymbols

open SE.ECS
open SE.Spatial.OctreeFlatten

type [<Measure>] L

type [<Struct>] Phi = {phi:double<V>}
type [<Struct>] Di = {di:double<m^2/s>}
type [<Struct>] AABB = {v_min:Vector3; v_max:Vector3}
// type [<Struct>] SurfaceCover = {sc:double}
// type [<Struct>] OverPotential = {eta:double<V>}
type [<Struct>] Electrode = | Anode | Cathode

[<Struct>]
type FacePatch = {
    I: int
    J: int
    Area: float
    Hp: float
    Hq: float
}

// Topology and leaf IDs must not change after the first solver call.
// Leaf order must match the contiguous Ci, Ri, Phi and Di component slices.
type FrozenLeaves = {
    Entities: Entities
    Nodes: int[]
    Litres: double<L>[]
    Faces: FacePatch[]
}

// type Ci = {c:double<mol/L>[]}
// type Ri = {r:double<mol/(L s)>[]}
type Concentrations = {c:double<mol/L>[][]}
type Rates = {r:double<mol/(L s)>[][]}

type Faces = {faces:FacePatch[]}
type Nodes = {nodes:int[]}
type Litres = {l:double<L>[]}

type SurfaceBubble = {
    Counts: int[]
    Gas: double<mol>[]
    Detached: double<mol>
}

type BubbleParameters = {
    Saturation: double<mol/m^3>
    NucleationIntensity: double<m^-2 s^-1>
    SeedRadius: double<m>
    GrowthCoefficient: double<m/s>
    DetachmentRadius: double<m>
    DetachmentRate: double<s^-1>
    Pressure: double<Pa>
    Temperature: double<K>
}


module Solver =
    let [<Literal>] cubicMetresPerLitre = 0.001<m^3/L>
    let [<Literal>] Species = 5
    let [<Literal>] F = 96485.33212<C/mol>
    let [<Literal>] R = 8.314462618<J/(mol K)>
    let mutable geometryScale = 1.0<m>

    let concentrationSI (c:double<mol/L>) =
        c / cubicMetresPerLitre

    let molarity (c:double<mol/m^3>) =
        c * cubicMetresPerLitre

    let H2, O2, OH, Kion, H2O = 0, 1, 2, 3, 4
    let z = [|0; 0; -1; 1; 0|]

    let mutable a = [|1.0; 1.0; 0.1; 0.1; 1.0|]
    let mutable T = 273.15<K>
    let mutable P = 101325.0<Pa>

    let mutable cathodeMetalPotential = -1.85<V>
    let mutable anodeMetalPotential = 1.65<V>
    let mutable cathodeStandardPotential = -1.828<V>
    let mutable anodeStandardPotential = 1.401<V>

    // Illustrative reference state, not calibrated electrode kinetics.
    // The existing `a` array defines the activities at this state.
    let mutable referenceH2 = 0.00078<mol/L>
    let mutable referenceO2 = 0.0013<mol/L>
    let mutable referenceOH = 0.5<mol/L>
    let mutable referenceH2O = 55.6<mol/L>
    let mutable cathodeReferenceCurrent = 0.003<A/m^2>
    let mutable anodeReferenceCurrent = 0.003<A/m^2>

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
        {hydrogenBubbles with Saturation = 1.3<mol/m^3>}

    let getId<'T> (a:'T) =
        let c = Components.get<'T>()
        let t = c.Entries
        let e = c.Entities

        let mutable i = 0
        let mutable idx = -1

        while i < t.Length && idx < 0 do
            if Object.ReferenceEquals(a, t[i]) then idx <- i
            i <- i + 1

        if idx >= 0 && idx < e.Count then
            e[idx]
        else
            failwith "entity of object were not found..."

    let cast_double<
        'T when 'T:struct
            and 'T:(new: unit -> 'T)
            and 'T:>ValueType>
        (values:Span<'T>) =
        MemoryMarshal.Cast<'T, double> values

    let tree_query (tree:Octree<Entity>) =
        let mutable a = UInt32.MaxValue
        let mutable b = UInt32.MinValue

        for u in tree.Nodes do
            if u.flag = Flag.Leaf then
                a <- min a !!u
                b <- max b !!u

        struct(a, b)

    let inline private finite x =
        Double.IsFinite(double x)

    let inline private coordinate (p:Vector3) = function
        | 0 -> p.X
        | 1 -> p.Y
        | 2 -> p.Z
        | _ -> p.Z

    let inline cellVolume (u:AABB) =
        let d = u.v_max - u.v_min
        double d.X * geometryScale *
        double d.Y * geometryScale *
        double d.Z * geometryScale

    let inline cellLitres (u:AABB) =
        cellVolume u / cubicMetresPerLitre

    let electrodeArea (u:AABB) =
        let d = u.v_max - u.v_min
        double d.X * geometryScale * double d.Z * geometryScale

    /// Leaves without an Electrode component have no electrode area.
    let private electrodeAreaOf (electrodes:Components<Electrode>) (e:Entity) (u:AABB) =
        if electrodes.Contains e then electrodeArea u else 0.0<m^2>

    /// Each shared patch is visited once, including coarse/fine interfaces.
    /// Callback arguments are node indices, area, and half-distances in SI units.
    let private visitFaces
        (iterate: (Octree<Entity> -> int -> unit) -> unit)
        (action: int -> int -> float -> float -> float -> unit) =

        iterate (fun t ni ->
            let u = t[ni]

            for axis in 0..2 do
                let plane = coordinate u.v_max axis
                let b, c = (axis+1)%3, (axis+2)%3

                let overlap dim (q:Node<Entity>) =
                    min (coordinate u.v_max dim) (coordinate q.v_max dim) -
                    max (coordinate u.v_min dim) (coordinate q.v_min dim)

                let rec descend (j:int) =
                    let q = t[j]

                    if q.flag <> Flag.Empty &&
                       coordinate q.v_min axis <= plane &&
                       plane < coordinate q.v_max axis &&
                       overlap b q > 0.0f &&
                       overlap c q > 0.0f then

                        match q.flag with
                        | Flag.Node ->
                            for k in q.children .. q.children+7 do
                                descend k

                        | Flag.Leaf when coordinate q.v_min axis = plane ->
                            let scale = float geometryScale

                            let area =
                                float (overlap b q) *
                                float (overlap c q) *
                                scale * scale

                            let hp =
                                float (coordinate (u.v_max-u.v_min) axis) *
                                scale / 2.0

                            let hq =
                                float (coordinate (q.v_max-q.v_min) axis) *
                                scale / 2.0

                            action ni j area hp hq

                        | Flag.Leaf -> ()
                        | _ -> failwith "Invalid octree flag."

                descend 0
        )

    let visitFacePatches
        (tree:Octree<Entity>)
        (action: int -> int -> float -> float -> float -> unit) =
        visitFaces tree.Iter action

    // Retain geometry and mappings, never component spans.
    let frozenLeaves (tree:Octree<Entity>) =
        let entities = tree.GetValues()
        let vbs = Components.get<AABB>()

        if entities.Length = 0 then
            invalidArg "tree" "Expected a nonempty frozen tree."

        let nodes = Array.zeroCreate entities.Length
        let denseIndex = Array.create tree.Nodes.Length -1
        let litres = Array.zeroCreate entities.Length
        let mutable i = 0

        for ni in 0 .. tree.Nodes.Length-1 do
            if tree[ni].flag = Flag.Leaf then
                if i > 0 && entities[i] <= entities[i-1] then
                    invalidArg "tree"
                        "Frozen leaf entities must be distinct and in component-storage order."

                nodes[i] <- ni
                denseIndex[ni] <- i
                litres[i] <- cellLitres vbs[!!tree[ni]]
                i <- i+1

        let faces =
            let patches = Collections.Generic.List<FacePatch>()
            visitFacePatches tree (fun ni nj area hp hq ->
                patches.Add {
                    I = denseIndex[ni]
                    J = denseIndex[nj]
                    Area = area
                    Hp = hp
                    Hq = hq
                })
            patches.ToArray()
            
        (entities, nodes, litres, faces)


    let private checkedSlice<'T> (entities:Entities) =
        let components = Components.get<'T>()
        let ids = components.Entities
        #if DEBUG
        let start =
            Array.BinarySearch(
                ids.Array, ids.Offset, ids.Count, entities[0])

        if start < 0 || start+entities.Count > ids.Offset+ids.Count then
            invalidOp
                $"Frozen entities are not contiguous in Components<{typeof<'T>.Name}>."

        for i in 0 .. entities.Count-1 do
            if ids.Array[start+i] <> entities[i] then
                invalidOp
                    $"Frozen entities do not match Components<{typeof<'T>.Name}> storage order."

        #endif
        Components.slice<'T> entities

    // Spans cannot be captured; each partition creates its own local span views.
    let private parallelFor num_threads count (action:int -> int -> unit) =
        if count > 0 then
            let options =
                ParallelOptions(MaxDegreeOfParallelism = num_threads)

            let partitions =
                Collections.Concurrent.Partitioner.Create(
                    0, count, max 1 ((count+num_threads-1)/num_threads))

            Parallel.ForEach(
                partitions,
                options,
                fun range -> action (fst range) (snd range))
            |> ignore


    let private radius
        (p:BubbleParameters)
        (amount:double<mol>) =

        let volume =
            float (amount * R * p.Temperature / p.Pressure)

        Math.Cbrt(3.0*volume/(2.0*Math.PI)) * 1.0<m>

    let private binIndex (r:double<m>) =
        bubbleBinUpper
        |> Array.findIndex (fun upper -> float r < upper)

    let private validateBubble (state:SurfaceBubble) =
        #if DEBUG
        if state.Counts.Length <> bubbleBinUpper.Length ||
           state.Gas.Length <> bubbleBinUpper.Length ||
           not (finite state.Detached) ||
           state.Detached < 0.0<mol> then
            failwith "Invalid bubble population."

        for i in 0 .. state.Counts.Length-1 do
            let count, gas = state.Counts[i], state.Gas[i]

            if count < 0 ||
               not (finite gas) ||
               gas < 0.0<mol> ||
               (count = 0 && gas <> 0.0<mol>) ||
               (count > 0 && gas <= 0.0<mol>) then
                failwith "Invalid bubble population bin."
        #endif
        ()

    // let surface_coverage entities =
    //     let electrodes = Components.slice<Electrode> entities
    //     let surface = Components.slice<SurfaceBubble> entities
    //     let coverage = Components.slice<SurfaceCover> entities
    //     let bvs = Components.get<AABB>()
    //     let n = surface.Length
        
    //     for i in 0..n-1 do
    //         let e = entities[i]
    //         let u = bvs[e]
    //         let v = electrodes[i]
    //         let state = surface[i]

    //         let d = u.v_max-u.v_min

    //         let area =
    //             double d.X * geometryScale *
    //             double d.Z * geometryScale

    //         validateBubble state

    //         let mutable footprint = 0.0<m^2>

    //         for i in 0 .. state.Counts.Length-1 do
    //             let count = state.Counts[i]

    //             if count > 0 then
    //                 let bubble =
    //                     if v.IsCathode then hydrogenBubbles
    //                     else oxygenBubbles

    //                 let r =
    //                     radius bubble (state.Gas[i]/float count)

    //                 footprint <-
    //                     footprint + float count*Math.PI*r*r

    //         coverage[i] <- {sc = 1.0-exp(-float (footprint/area))}
            
            
    /// Max-norm; any non-finite entry yields infinity. SIMD over Vector<double>.
    let norm count (span:Span<float>) =
        let width = Vector<float>.Count
        let inf = Vector<float>(infinity)
        let mutable acc = Vector<float>.Zero
        let mutable i = 0
        let mutable finiteOnly = true

        if Vector.IsHardwareAccelerated then
            while finiteOnly && i <= count-width do
                let v = Vector.Abs(Vector<float>(Span<float>.op_Implicit(span.Slice(i, width))))

                // Also false for NaN, so non-finite values are caught.
                if Vector.LessThanAll(v, inf) then
                    acc <- Vector.Max(acc, v)
                    i <- i+width
                else
                    finiteOnly <- false

        if not finiteOnly then
            infinity
        else
            let mutable result = 0.0

            for k in 0 .. width-1 do
                result <- max result acc[k]

            while i < count do
                let x = span[i]

                result <-
                    max result
                        (if Double.IsFinite x then abs x else infinity)

                i <- i+1

            result

    /// Dot product over the first `count` entries. SIMD over Vector<double>.
    let dot count (x:Span<float>) (y:Span<float>) =
        let width = Vector<float>.Count
        let mutable acc = Vector<float>.Zero
        let mutable i = 0

        if Vector.IsHardwareAccelerated then
            while i <= count-width do
                let vx = Vector<float>(Span<float>.op_Implicit(x.Slice(i, width)))
                let vy = Vector<float>(Span<float>.op_Implicit(y.Slice(i, width)))
                acc <- Vector.FusedMultiplyAdd(vx, vy, acc)
                i <- i+width

        let mutable result = Vector.Sum acc

        while i < count do
            result <- result+x[i]*y[i]
            i <- i+1

        result


    let surfaceCoverage (v:Electrode) (state:SurfaceBubble) (u:AABB) =
        let d = u.v_max-u.v_min
        let area =
            double d.X * geometryScale *
            double d.Z * geometryScale

        validateBubble state

        let mutable footprint = 0.0<m^2>
        for i in 0 .. state.Counts.Length-1 do
            let count = state.Counts[i]

            if count > 0 then
                let bubble =
                    if v.IsCathode then hydrogenBubbles
                    else oxygenBubbles
                let r =
                    radius bubble (state.Gas[i]/float count)
                footprint <-
                    footprint + float count*Math.PI*r*r

        1.0-exp(-float (footprint/area))

        // | ValueNone, _ -> 0.0

        // | ValueSome _, ValueNone ->
        //     failwith "Electrode entity requires SurfaceBubble."


    // let calculate_overpotential (electrolyte:double<V>) entities =
    //     let electrodes = Components.slice<Electrode> entities
    //     let etas = Components.slice<OverPotential> entities
    //     let surface = Components.slice<SurfaceBubble> entities
    //     let coverage = Components.slice<SurfaceCover> entities
    //     let bvs = Components.get<AABB>()
    //     let n = surface.Length
    //     let aOH = a[OH]
    //     let aH2O = a[H2O]
    //     let aH2 = a[H2]
    //     let aO2 = a[O2]
    //     let temperature = T

    //     for i in 0..n-1 do
    //         match electrodes[i] with
    //         | Cathode ->
    //             let metal = cathodeMetalPotential
    //             let standard = cathodeStandardPotential            
    //             let oh = log aOH
    //             let water = log aH2O
    //             let electrons = 2.0
    //             let logQ = log aH2+2.0*oh-2.0*water
    //             etas[i] <- {eta = metal-electrolyte - (standard-R*temperature/(electrons*F)*logQ)}

    //         | Anode ->
    //             let metal = anodeMetalPotential
    //             let standard = anodeStandardPotential            
    //             let oh = log aOH
    //             let water = log aH2O
    //             let electrons = 4.0
    //             let logQ = 4.0*oh-log aO2-2.0*water
    //             etas[i] <- {eta = metal-electrolyte - (standard-R*temperature/(electrons*F)*logQ)}
        

    let CalculateOverpotential
        (electrode:Electrode)
        // (u:Node<Entity>)
        (metal:double<V>)
        (electrolyte:double<V>)
        (standard:double<V>)
        aH2 aO2 aOH aH2O
        (temperature:double<K>) =

        match electrode with
        | Cathode ->
            let oh = log aOH
            let water = log aH2O
            let electrons = 2.0
            let logQ = log aH2+2.0*oh-2.0*water

            metal-electrolyte -
                (standard-R*temperature/(electrons*F)*logQ)

        | Anode ->
            let oh = log aOH
            let water = log aH2O
            let electrons = 4.0
            let logQ = 4.0*oh-log aO2-2.0*water

            metal-electrolyte -
                (standard-R*temperature/(electrons*F)*logQ)

    // Illustrative reference-potential kinetics. At the reference state the
    // current density is jRef*(exp(0.5*x)-exp(-0.5*x)). The powers below
    // enforce the existing Nernst reaction quotient for these exponents;
    // they are not fitted reaction orders. Gas concentrations are dissolved.
    let private electrodeKinetics
        (electrode:Electrode)
        (state:SurfaceBubble)
        (u:AABB)
        idx
        (concentrations:double<mol/L>[][])
        aH2 aO2 aOH aH2O =


        #if DEBUG
        // if concentrations.Length <> Species ||
        //    (concentrations |> Array.exists (fun c -> not (finite c) || c < 0.0<mol/L>)) then
        //     failwith "Invalid electrode concentrations."
            
        if not (finite referenceH2 && finite referenceO2 &&
                finite referenceOH && finite referenceH2O) ||
           referenceH2 <= 0.0<mol/L> || referenceO2 <= 0.0<mol/L> ||
           referenceOH <= 0.0<mol/L> || referenceH2O <= 0.0<mol/L> then
            failwith "Reference concentrations must be positive and finite."

        if [|aH2; aO2; aOH; aH2O|]
           |> Array.exists (fun value -> not (Double.IsFinite value) || value <= 0.0) then
            failwith "Reference activities must be positive and finite."

        if not (finite T) || T <= 0.0<K> then
            failwith "Temperature must be positive and finite."
        #endif

        let h2 = float (concentrations[H2][idx]/referenceH2)
        let o2 = float (concentrations[O2][idx]/referenceO2)
        let oh = float (concentrations[OH][idx]/referenceOH)
        let water = float (concentrations[H2O][idx]/referenceH2O)

        let metal, standard, jRef, anodic, cathodic =
            match electrode with
            | Cathode ->
                cathodeMetalPotential, cathodeStandardPotential,
                cathodeReferenceCurrent, sqrt h2 * oh, water
            | Anode ->
                anodeMetalPotential, anodeStandardPotential,
                anodeReferenceCurrent, oh, sqrt (sqrt o2) * sqrt water

        if not (finite jRef) || jRef <= 0.0<A/m^2> then
            failwith "Reference exchange current must be positive and finite."

        let eta0 =
            CalculateOverpotential
                electrode metal 0.0<V> standard
                aH2 aO2 aOH aH2O T

        let scale = float jRef * (1.0-surfaceCoverage electrode state u)
        let forward = scale * anodic
        let backward = scale * cathodic

        if not (finite eta0 && Double.IsFinite forward && Double.IsFinite backward) then
            failwith "Non-finite electrode kinetics."

        struct (float eta0, forward, backward)

    // Returns current density and its positive derivative with respect to
    // overpotential; concentrations and coverage are frozen during a solve.
    let private kineticCurrent eta0 forward backward potential =
        let scale = float (F/(R*T))
        let x = 0.5*scale*(eta0-potential)
        let oxidation = forward*exp x
        let reduction = backward*exp -x
        struct (oxidation-reduction, 0.5*scale*(oxidation+reduction))

    /// Current is per total geometric electrode area.
    /// Coverage and concentrations stay fixed throughout each potential solve.
    let electrodeCurrent
        (electrode:Electrode)
        (state:SurfaceBubble)
        (u:AABB)
        idx
        (concetrations:double<mol/L>[][])
        (potential:double<V>)
        aH2 aO2 aOH aH2O =

        let struct (eta0, forward, backward) =
            electrodeKinetics electrode state u idx concetrations aH2 aO2 aOH aH2O

        let struct (current, slope) =
            kineticCurrent eta0 forward backward (float potential)

        struct (current*1.0<A/m^2>, slope*1.0<A/(m^2 V)>)


    let reactionRates
        (electrode:Electrode)
        (u:AABB)
        idx
        (rates: double<mol/(L s)>[][])
        (j:double<A/m^2>) =

        #if DEBUG
        if not (finite j) then
            invalidArg "j" "Current density is not finite."

        if rates.Length <> Species then
            failwith $"Expected {Species} reaction-rate entries."
        #endif

        // for r in rates do
            // r[idx] <- 0.0<mol/(L s)>

        match electrode with
        | Cathode ->
            let q =
                j*electrodeArea u/(F*cellLitres u)

            rates[H2][idx] <- -q/2.0
            rates[OH][idx] <- -q
            rates[H2O][idx] <- q

        | Anode ->
            let q =
                j*electrodeArea u/(F*cellLitres u)

            rates[O2][idx] <- q/4.0
            rates[OH][idx] <- -q
            rates[H2O][idx] <- q/2.0


    /// `tree` is the entity that owns the tree's FrozenLeaves, Concentrations and Rates.
    /// Leaves without an Electrode component have zero reaction rates.
    let updateReactionRates (tree:Entity) =
        let leaves = get<FrozenLeaves> tree
        let entities = leaves.Entities
        let electrodes = Components.get<Electrode>()
        let states = Components.get<SurfaceBubble>()
        let bvs = Components.slice<AABB> entities
        let potentials = cast_double (Components.slice<Phi> entities)
        let n = entities.Count

        let concentrations = (get<Concentrations> tree).c
        let rates = (get<Rates> tree).r

        for r in rates do
            Array.Clear(r)

        for i in 0..n-1 do
            let e = entities[i]

            if electrodes.Contains e then
                let electrode = electrodes[e]
                let u = bvs[i]

                let struct (j, _) =
                    electrodeCurrent
                        electrode states[e] u i concentrations
                        (potentials[i]*1.0<V>)
                        a[H2] a[O2] a[OH] a[H2O]

                reactionRates electrode u i rates j


    // let validateState (tree:Octree<Entity>) =
    //     let leaves = frozenLeaves tree

    //     let concentrations =
    //         checkedSlice<Ci> leaves.Entities

    //     let potentials =
    //         cast_double (checkedSlice<Phi> leaves.Entities)

    //     let diffusivities =
    //         cast_double (checkedSlice<Di> leaves.Entities)

    //     let rates =
    //         checkedSlice<Ri> leaves.Entities

    //     let mutable anodes, cathodes = 0, 0

    //     for i in 0 .. leaves.Entities.Count-1 do
    //         let u = tree[leaves.Nodes[i]]
    //         let size = u.v_max-u.v_min
    //         let amounts = concentrations[i].c

    //         if not (finite size.X && finite size.Y && finite size.Z) ||
    //            size.X <= 0.0f ||
    //            size.Y <= 0.0f ||
    //            size.Z <= 0.0f then
    //             failwith "Invalid leaf geometry."

    //         if amounts.Length <> Species ||
    //            (amounts
    //             |> Array.exists (fun x ->
    //                 not (finite x) || x < 0.0<mol/L>)) ||
    //            amounts[OH] <= 0.0<mol/L> ||
    //            amounts[Kion] <= 0.0<mol/L> then
    //             failwith
    //                 "Invalid concentration; OH- and K+ must remain positive."

    //         if not (Double.IsFinite potentials[i] &&
    //                 Double.IsFinite diffusivities[i]) ||
    //            diffusivities[i] <= 0.0 then
    //             failwith
    //                 "Expected finite potential and positive diffusion coefficient."

    //         if rates[i].r.Length <> Species then
    //             failwith $"Expected {Species} reaction-rate entries."

    //         match tryGet<Electrode> !!u with
    //         | ValueSome Anode ->
    //             anodes <- anodes+1
    //             surfaceCoverage u |> ignore

    //         | ValueSome Cathode ->
    //             cathodes <- cathodes+1
    //             surfaceCoverage u |> ignore

    //         | ValueNone -> ()

    //     if anodes = 0 || cathodes = 0 then
    //         failwith "Both electrodes must be present."

    /// Two-point normal-flux approximation.
    /// Coarse/fine tangential offsets are not reconstructed.
    let private patchCoefficients
        (diffusivities:Span<double>)
        (concentrations:double<mol/L>[][])
        (patch:FacePatch) =

        let i, j = patch.I, patch.J
        let area, hp, hq =
            patch.Area, patch.Hp, patch.Hq

        let coefficient =
            area/(hp/diffusivities[i]+hq/diffusivities[j])

        // let pc = concentrations[i]
        // let qc = concentrations[j]
        let c = concentrations

        let cpK = float (concentrationSI (c[Kion][i]))
        let cqK = float (concentrationSI (c[Kion][j]))
        let cpOH = float (concentrationSI (c[OH][i]))
        let cqOH = float (concentrationSI (c[OH][j]))

        let atFaceK =
            (hq*cpK+hp*cqK)/(hp+hq)

        let atFaceOH =
            (hq*cpOH+hp*cqOH)/(hp+hq)

        let diffusion =

            float F*coefficient*(cpK-cqK-cpOH+cqOH)

        let conductance =
            float (F*F/(R*T))*coefficient*(atFaceK+atFaceOH)

        struct (coefficient, diffusion, conductance)

    let inline private stackalloc<'T when 'T:unmanaged> n = SE.UnsafeOps.stackalloc<'T> n
    let inline private rent<'T when 'T:unmanaged> n = SE.NativeArray.rent<'T> n

    /// One zeroed scratch buffer per worker thread; release with `releaseWorkers`.
    let private createWorkers length =
        new ThreadLocal<SE.narray<double>>(
            (fun () ->
                let w = rent<double> length
                w.AsSpan().Clear()
                w),
            true)

    let private releaseWorkers (workers:ThreadLocal<SE.narray<double>>) =
        try
            for w in workers.Values do
                SE.NativeArray.delete w
        finally
            workers.Dispose()

    let private assembleFaces
        (workers:ThreadLocal<SE.narray<double>>)
        count
        (patches:FacePatch[])
        (targets:SE.narray<SE.narray<double>>)
        (action:SE.narray<float> -> int -> int -> unit) =

        let length = Checked.(*) count targets.Length

        parallelFor 4 patches.Length (fun first last ->
            let scratch = workers.Value
            action scratch first last)

        for worker in workers.Values do
            let values = worker.AsSpan().Slice(0, length)

            for slot in 0 .. targets.Length-1 do
                let mutable target = targets[slot]

                for i in 0 .. count-1 do
                    target[i] <-
                        target[i]+values[slot*count+i]

            values.Clear()

    // let private transitionLeaves
    //     (source:Octree<Entity>)
    //     (destination:Octree<Entity>) =

    //     if obj.ReferenceEquals(source, destination) then
    //         invalidArg "destination"
    //             "Source and destination trees must be distinct."

    //     let fromLeaves, toLeaves =
    //         frozenLeaves source, frozenLeaves destination

    //     if fromLeaves.Entities.Count <> toLeaves.Entities.Count then
    //         invalidArg "destination"
    //             "Source and destination leaf counts must match."

    //     let sources = checkedSlice<Ci> fromLeaves.Entities
    //     let targets = checkedSlice<Ci> toLeaves.Entities
    //     let _ = checkedSlice<Phi> toLeaves.Entities

    //     let ids =
    //         Collections.Generic.HashSet<Entity>()

    //     let arrays =
    //         Collections.Generic.HashSet<double<mol/L>[]>(
    //             HashIdentity.Reference)

    //     let counts =
    //         Collections.Generic.HashSet<int[]>(
    //             HashIdentity.Reference)

    //     let gases =
    //         Collections.Generic.HashSet<double<mol>[]>(
    //             HashIdentity.Reference)

    //     let electrodes = Components.get<Electrode>()
    //     let bubbles = Components.get<SurfaceBubble>()

    //     for i in 0 .. fromLeaves.Entities.Count-1 do
    //         let u = source[fromLeaves.Nodes[i]]
    //         let v = destination[toLeaves.Nodes[i]]

    //         if u.v_min <> v.v_min || u.v_max <> v.v_max then
    //             invalidArg "destination"
    //                 "Source and destination leaves must have matching AABBs in dense order."

    //         if not (ids.Add fromLeaves.Entities[i]) ||
    //            not (ids.Add toLeaves.Entities[i]) ||
    //            not (arrays.Add sources[i].c) ||
    //            not (arrays.Add targets[i].c) then
    //             invalidArg "destination"
    //                 "Each leaf must own an independent entity and concentration array."

    //         if targets[i].c.Length <> Species then
    //             invalidArg "destination"
    //                 "Invalid destination concentration length."

    //         let kind e =
    //             if electrodes.Contains e then
    //                 ValueSome electrodes[e]
    //             else
    //                 ValueNone

    //         if kind u.value <> kind v.value then
    //             invalidArg "destination"
    //                 "Source and destination electrode kinds must match."

    //         if electrodes.Contains u.value then
    //             let old = bubbles[u.value]
    //             let next = bubbles[v.value]

    //             validateBubble old
    //             validateBubble next

    //             if not (counts.Add old.Counts) ||
    //                not (counts.Add next.Counts) ||
    //                not (gases.Add old.Gas) ||
    //                not (gases.Add next.Gas) then
    //                 invalidArg "destination"
    //                     "Each electrode must own independent bubble arrays."

    //     fromLeaves, toLeaves

        // let s = SE.NativeArray.rent<'T> n
        // // s.AsSpan().Clear()
        // s

    // let private rent<'T> n = MemoryPool<'T>.Shared.Rent n

    /// Face geometry is cached for the frozen tree.
    /// Physical coefficients are refreshed once per solve.
    /// ECS storage must not be structurally modified during this call.
    // Kept out of SolvePotential and fully optimized: tier-0/OSR on the .NET 11 preview JIT corrupted the loop locals.
    [<System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)>]
    let private prepareElectrodes
        (entityIds:Entity[]) (bvs:Span<AABB>) count
        (electrodes:Components<Electrode>) (states:Components<SurfaceBubble>)
        (concentrations:double<mol/L>[][])
        (signedArea:Span<double>) (eta0:Span<double>)
        (anodicFactor:Span<double>) (cathodicFactor:Span<double>) =
        let mutable areaSum = 0.0
        let mutable minArea = infinity
        for i in 0 .. count-1 do
            let e = entityIds[i]
            let u = bvs[i]
            let area = float (electrodeAreaOf electrodes e u)

            if area > 0.0 then
                areaSum <- areaSum+area
                minArea <- min minArea area
                let electrode = electrodes[e]
                let state = states[e]

                let anode =
                    electrode = Anode

                signedArea[i] <-
                    if anode then area else -area

                let struct (referenceEta, forward, backward) =
                    electrodeKinetics
                        electrode state u i concentrations a[H2] a[O2] a[OH] a[H2O]

                eta0[i] <- referenceEta
                anodicFactor[i] <- forward
                cathodicFactor[i] <- backward

        struct (areaSum, minArea)

    // AggressiveOptimization skips tier-0/OSR, which miscompiles the locals of this method on the .NET 11 preview JIT
    [<System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)>]
    let SolvePotential (tree:Octree<Entity>) =
        // validateState tree

        // let leaves = frozenLeaves tree
        let tree_e = getId tree
        let leaves = get<FrozenLeaves> tree_e
        let entities = leaves.Entities
        let electrodes = Components.get<Electrode>()
        let states = Components.get<SurfaceBubble>()
        let bvs = Components.slice<AABB> entities
        let count = entities.Count
        let patches = leaves.Faces

        use coefficients = rent<double> (patches.Length * 2)           

        let mutable diffusion =
            coefficients.Slice(0, patches.Length)

        let mutable conductance =
            coefficients.Slice(patches.Length, patches.Length)

        let diffusivities =
            cast_double (Components.slice<Di> entities)

        let concentrations =
            (get<Concentrations> tree_e).c

        for fi in 0 .. patches.Length-1 do
            let struct (_, d, g) =
                patchCoefficients
                    diffusivities concentrations patches[fi]

            diffusion[fi] <- d
            conductance[fi] <- g

        // use workspace =
        //     new PooledBuffer<double>(Checked.(*) count 17)

        use faceWorkers = createWorkers (Checked.(*) count 2)

        // let slice slot =
        //     workspace.Slice(slot*count, count)

        use mutable phi = rent<double> count
        use mutable r = rent<double> count
        use mutable diagonal = rent<double> count
        use mutable slope = rent<double> count

        use mutable correction = rent<double> count
        use mutable remaining = rent<double> count

        use mutable preconditioned = rent<double> count
        use mutable direction = rent<double> count
        use mutable product = rent<double> count

        use mutable candidate = rent<double> count

        use mutable trialResidual = rent<double> count
        use mutable trialDiagonal = rent<double> count
        use mutable trialSlope = rent<double> count

        use mutable signedArea = rent<double> count
        use mutable eta0 = rent<double> count
        use mutable anodicFactor = rent<double> count
        use mutable cathodicFactor = rent<double> count

        // Rented buffers are not zeroed; non-electrode leaves must read as zero.
        signedArea.AsSpan().Clear()
        eta0.AsSpan().Clear()
        anodicFactor.AsSpan().Clear()
        cathodicFactor.AsSpan().Clear()

        let potentials =
            cast_double (Components.slice<Phi> entities)

        potentials.CopyTo(phi.AsSpan())

        let struct (areaSum, minArea) =
            prepareElectrodes
                (entities.ToArray()) bvs count electrodes states concentrations
                (signedArea.AsSpan()) (eta0.AsSpan())
                (anodicFactor.AsSpan()) (cathodicFactor.AsSpan())

        let faces targets action =
            assembleFaces
                faceWorkers count patches targets
                (fun scratch first last ->
                    let ds = diffusion
                    let gs = conductance

                    for fi in first .. last-1 do
                        let patch = patches[fi]

                        action scratch
                            patch.I patch.J ds[fi] gs[fi])

        let residual
            (p:SE.narray<float>)
            (r:SE.narray<float>)
            (diagonal:SE.narray<float>)
            (slope:SE.narray<float>) =

            let mutable p = p
            let mutable r = r
            let mutable diagonal = diagonal
            let mutable slope = slope

            r.AsSpan().Clear()
            diagonal.AsSpan().Clear()
            slope.AsSpan().Clear()

            use mutable _faces = rent<SE.narray<double>> 2
            _faces[0] <- r
            _faces[1] <- diagonal
            
            faces _faces
                (fun (scratch:SE.narray<double>) i j diffusion conductance ->
                    let current =
                        diffusion+conductance*(p[i]-p[j])

                    let mutable scratch = scratch  // to force the compiler that it is mutable indeed
                    scratch[i] <- scratch[i]+current
                    scratch[j] <- scratch[j]-current
                    scratch[count+i] <- scratch[count+i]+conductance
                    scratch[count+j] <- scratch[count+j]+conductance
                )

            let mutable ia, ic = 0.0, 0.0

            for ni in 0 .. count-1 do
                let area = abs signedArea[ni]

                if area > 0.0 then
                    let struct (density, derivative) =
                        kineticCurrent eta0[ni]
                            anodicFactor[ni] cathodicFactor[ni]
                            p[ni]

                    let current = area*density

                    slope[ni] <- area*derivative
                    diagonal[ni] <- diagonal[ni]+slope[ni]
                    r[ni] <- r[ni]-current

                    if signedArea[ni] > 0.0 then
                        ia <- ia+current
                    else
                        ic <- ic+current

            ia, ic

        let tolerance = 1e-8*minArea
        let mutable converged = false
        let mutable iteration = 0
        let mutable ia, ic = 0.0, 0.0

        // Exponential-dominated Newton steps move only about 2*R*T/F volts.
        let maxNewtonIterations = 200

        while not converged && iteration < maxNewtonIterations do
            let anode, cathode =
                residual phi r diagonal slope

            let error = norm count (r.AsSpan())
            ia <- anode
            ic <- cathode

            converged <-
                error <= tolerance &&
                abs(anode+cathode) <= 1e-8*areaSum

            if not converged then
                if not (Double.IsFinite error) then
                    failwith "Non-finite potential residual."

                correction.AsSpan().Clear()

                for ni in 0 .. count-1 do
                    if not (Double.IsFinite diagonal[ni]) ||
                       diagonal[ni] <= 0.0 then
                        failwith "Singular potential equation."

                for ni in 0 .. count-1 do
                    remaining[ni] <- -r[ni]

                    preconditioned[ni] <-
                        remaining[ni]/diagonal[ni]

                    direction[ni] <-
                        preconditioned[ni]

                let mutable rz =
                    dot count (remaining.AsSpan()) (preconditioned.AsSpan())

                let mutable linearIteration = 0

                let linearTolerance =
                    max (0.01*error) (0.01*tolerance)

                while norm count (remaining.AsSpan()) > linearTolerance &&
                      linearIteration < 2000 do

                    parallelFor 4 count (fun first last ->
                        let output = product.AsSpan()
                        let slopes = slope.AsSpan()
                        let directions = direction.AsSpan()

                        for ni in first .. last-1 do
                            output[ni] <-
                                slopes[ni]*directions[ni])

                    use mutable _faces = rent<SE.narray<double>> 1
                    _faces[0] <- product
                    faces _faces (fun (scratch:SE.narray<double>) i j _ g ->
                        let current =
                            g*(direction[i]-direction[j])

                        let mutable scratch = scratch
                        scratch[i] <- scratch[i]+current
                        scratch[j] <- scratch[j]-current)

                    let denominator =
                        dot count (direction.AsSpan()) (product.AsSpan())

                    if not (Double.IsFinite denominator) ||
                       denominator <= 0.0 then
                        failwith "Potential CG breakdown."

                    let alpha = rz/denominator

                    parallelFor 4 count (fun first last ->
                        let mutable corrections = correction
                        let mutable directions = direction
                        let mutable residuals = remaining
                        let mutable products = product
                        let mutable pc = preconditioned
                        let mutable diagonals = diagonal

                        for ni in first .. last-1 do
                            corrections[ni] <-
                                corrections[ni]+alpha*directions[ni]

                            residuals[ni] <-
                                residuals[ni]-alpha*products[ni]

                            pc[ni] <-
                                residuals[ni]/diagonals[ni])


                    let nextRz =
                        dot count (remaining.AsSpan()) (preconditioned.AsSpan())

                    let beta = nextRz/rz

                    parallelFor 4 count (fun first last ->
                        let mutable directions = direction
                        let mutable pc = preconditioned

                        for ni in first .. last-1 do
                            directions[ni] <-
                                pc[ni]+beta*directions[ni])

                    rz <- nextRz
                    linearIteration <- linearIteration+1

                if norm count (remaining.AsSpan()) > linearTolerance then
                    failwith "Potential linear solve did not converge."

                let mutable damping = 1.0
                let mutable accepted = false

                while not accepted && damping >= 1e-6 do
                    parallelFor 4 count (fun first last ->
                        let mutable output = candidate
                        let mutable potentials = phi
                        let mutable corrections = correction

                        for ni in first .. last-1 do
                            output[ni] <-
                                potentials[ni]+damping*corrections[ni])

                    residual candidate trialResidual trialDiagonal trialSlope |> ignore

                    if norm count (trialResidual.AsSpan()) < error then
                        candidate.AsSpan().CopyTo(phi.AsSpan())
                        accepted <- true
                    else
                        damping <- damping/2.0

                if not accepted then
                    failwith "Potential line search failed."

            iteration <- iteration+1

        // The last accepted correction has not yet been checked by the loop.
        let finalAnode, finalCathode =
            residual phi r diagonal slope

        ia <- finalAnode
        ic <- finalCathode

        let finalError = norm count (r.AsSpan())
        let imbalance = abs (ia+ic)
        let balanceTolerance = 1e-8*areaSum

        if finalError > tolerance || imbalance > balanceTolerance ||
           not (Double.IsFinite finalError && Double.IsFinite imbalance) then
            failwithf
                "Potential solve did not converge after %d iterations: residual %.6g A (tolerance %.6g A), current imbalance %.6g A (tolerance %.6g A)."
                iteration finalError tolerance imbalance balanceTolerance

        phi.AsSpan().CopyTo(
            cast_double (Components.slice<Phi> entities))

        releaseWorkers faceWorkers

        ia*1.0<A>, ic*1.0<A>


    /// Frozen trees must have matching AABBs in dense order and independent state.
    /// `updateRates` receives the entity that owns the tree's FrozenLeaves,
    /// Concentrations and Rates (e.g. `updateReactionRates`); it is called once,
    /// serially, and must not structurally modify ECS storage.
    let Step
        (dt:double<s>)
        (temperature:double<K>)
        (updateRates:Entity -> unit)
        (tree:Octree<Entity>)
        (next:Octree<Entity>) =

        if not (finite dt) || dt <= 0.0<s> then
            invalidArg "dt" "Expected positive finite time step."

        if temperature <> T then
            invalidArg "temperature"
                "Must match the potential/kinetics temperature."

        // validateState tree

        let tree_e = getId tree
        let next_e = getId next
        let leaves, nextLeaves =
            (get<FrozenLeaves> tree_e), (get<FrozenLeaves> next_e)

        let entities = leaves.Entities
        let nextEntities = nextLeaves.Entities
        let count = entities.Count
        let patches = leaves.Faces

        if nextEntities.Count <> count then
            invalidArg "next" "Source and destination leaf counts must match."

        let vectorLength =
            Checked.(*) count Species

        use mutable net = rent<double> vectorLength
        use mutable concentrations = rent<double> vectorLength
        use mutable rates = rent<double> vectorLength

        net.AsSpan().Clear()

        use mutable netBySpecies = rent<SE.narray<double>> Species
        for si in 0..Species-1 do
            netBySpecies[si] <- net.Slice(si*count, count) 

        use faceWorkers = createWorkers vectorLength

        use nonMonotone =
            new ThreadLocal<bool>((fun () -> false), true)

        let _concentrations = (get<Concentrations> tree_e).c

        assembleFaces
            faceWorkers count patches netBySpecies
            (fun scratch first last ->
                let diffusivities =
                    cast_double (Components.slice<Di> entities)

                let potentials =
                    cast_double (Components.slice<Phi> entities)

                let mutable output = scratch

                for fi in first .. last-1 do
                    let patch = patches[fi]
                    let i, j = patch.I, patch.J
                    let hp, hq = patch.Hp, patch.Hq

                    let k =
                        patch.Area/
                            (hp/diffusivities[i]+hq/diffusivities[j])

                    let potentialDifference =
                        potentials[j]-potentials[i]

                    for si in 0 .. Species-1 do
                        let psi =
                            float z[si] *
                            float (F/(R*T)) *
                            potentialDifference

                        let fromP =
                            1.0-psi*hq/(hp+hq)

                        let fromQ =
                            1.0+psi*hp/(hp+hq)

                        let pc = _concentrations[si][i]
                        let qc = _concentrations[si][j]

                        if fromP < 0.0 || fromQ < 0.0 then
                            nonMonotone.Value <- true
                        else
                            let rate =
                                k*(
                                    fromP*float (concentrationSI pc) -
                                    fromQ*float (concentrationSI qc)
                                )

                            let pi, qi =
                                si*count+i, si*count+j

                            output[pi] <- output[pi]+rate
                            output[qi] <- output[qi]-rate)

        releaseWorkers faceWorkers

        if nonMonotone.Values |> Seq.exists id then
            failwith
                "Centered migration is non-monotone; refine or use exponential fitting."

        let amounts =
            (get<Concentrations> tree_e).c

        updateRates tree_e

        let sources =
            (get<Rates> tree_e).r

        // Interleaved layout: index = ni*Species+si.
        for ni in 0 .. count-1 do
            for si in 0 .. Species-1 do
                let index = ni*Species+si

                concentrations[index] <- float (amounts[si][ni])
                rates[index] <- float (sources[si][ni])

        parallelFor 4 count (fun first last ->
            let mutable cs = concentrations
            let mutable rs = rates
            let mutable fluxes = net

            for ni in first .. last-1 do
                let litres = leaves.Litres[ni]

                for si in 0 .. Species-1 do
                    let index = ni*Species+si

                    let outward =
                        fluxes[si*count+ni]*1.0<mol/s>

                    let amount =
                        cs[index]*1.0<mol/L> -
                        dt*outward/litres +
                        dt*rs[index]*1.0<mol/(L s)>

                    cs[index] <- float amount)

        // Serial validation preserves direct exception types.
        for ni in 0 .. count-1 do
            for si in 0 .. Species-1 do
                let amount =
                    concentrations[ni*Species+si]*1.0<mol/L>

                if not (finite amount) || amount < 0.0<mol/L> then
                    failwith
                        "Invalid updated concentration; reduce dt or check reaction depletion."

        let electrodes =
            Components.get<Electrode>()

        let bubbles =
            Components.get<SurfaceBubble>()

        let destinations = (get<Concentrations> next_e).c

        (cast_double (Components.slice<Phi> entities))
            .CopyTo(cast_double (Components.slice<Phi> nextEntities))

        parallelFor 4 count (fun first last ->
            let cs = concentrations

            for ni in first .. last-1 do
                for si in 0 .. Species-1 do
                    destinations[si][ni] <- cs[ni*Species+si]*1.0<mol/L>

                if electrodes.Contains entities[ni] then
                    let b =
                        bubbles[entities[ni]]

                    let destinationBubble =
                        bubbles[nextEntities[ni]]

                    Array.Copy(b.Counts, destinationBubble.Counts, b.Counts.Length)
                    Array.Copy(b.Gas, destinationBubble.Gas, b.Gas.Length)

                    bubbles[nextEntities[ni]] <- {
                        destinationBubble with
                            Detached = b.Detached
                    })


    /// Parallel stochastic traversal using Random.Shared.
    let advanceBubbles
        (dt:double<s>)
        (source:Octree<Entity>)
        (destination:Octree<Entity>) =

        if not (finite dt) || dt <= 0.0<s> then
            invalidArg "dt" "Expected positive finite time step."

        let tree_e = getId source
        let next_e = getId destination
        let leaves, nextLeaves =
            (get<FrozenLeaves> tree_e), (get<FrozenLeaves> next_e)
            // transitionLeaves source destination

        let entities = leaves.Entities
        let nextEntities = nextLeaves.Entities

        let probability rate =
            1.0-exp(-float (rate*dt))

        let bubbles =
            Components.get<SurfaceBubble>()

        let nextDouble () =
            Random.Shared.NextDouble()

        let maxEvents = 1_000_000

        let poisson mean =
            if not (Double.IsFinite mean) ||
               mean < 0.0 ||
               mean > float maxEvents then
                failwith
                    "Nucleation event rate is too large for this implementation."

            let mutable time = 0.0
            let mutable count = 0
            let mutable running = mean > 0.0

            while running do
                time <- time-log(1.0-nextDouble())

                if time > mean then
                    running <- false
                else
                    count <- count+1

                    if count > maxEvents then
                        failwith
                            "Too many nucleation events in one step."

            count

        let electrodes = Components.get<Electrode>()
        let states = Components.get<SurfaceBubble>()
        let bvs = Components.get<AABB>()

        let advance (concentration:Concentrations) ni =
            // let u = source[leaves.Nodes[ni]]
            let e = entities[ni]
            let u = bvs[e]
            let nextEntity = nextEntities[ni]

            if electrodes.Contains e then
                let v = electrodes[e]
                let state = states[e]
                // Per-leaf buffer: leaves are processed in parallel.
                let demand = Array.zeroCreate<float> bubbleBinUpper.Length

                let gas, p =
                    if electrodes[e].IsCathode then
                        H2, hydrogenBubbles
                    else
                        O2, oxygenBubbles

                if not (
                    finite p.Saturation &&
                    finite p.NucleationIntensity &&
                    finite p.SeedRadius &&
                    finite p.GrowthCoefficient &&
                    finite p.DetachmentRadius &&
                    finite p.DetachmentRate &&
                    finite p.Pressure &&
                    finite p.Temperature) ||
                   p.Saturation < 0.0<mol/m^3> ||
                   p.NucleationIntensity < 0.0<m^-2 s^-1> ||
                   p.SeedRadius <= 0.0<m> ||
                   p.GrowthCoefficient < 0.0<m/s> ||
                   p.DetachmentRate < 0.0<s^-1> ||
                   p.DetachmentRadius <= 0.0<m> ||
                   p.Pressure <= 0.0<Pa> ||
                   p.Temperature <= 0.0<K> then
                    failwith "Invalid bubble parameters."

                surfaceCoverage v state u |> ignore

                let old = bubbles[e]
                let amounts = concentration.c

                let dissolved =
                    amounts[gas][ni] * leaves.Litres[ni]

                if not (finite dissolved) || dissolved < 0.0<mol> then
                    failwith "Invalid dissolved gas."

                let excess =
                    max 0.0<mol>
                        (dissolved-p.Saturation*cellVolume u)

                let seed =
                    p.Pressure *
                    ((2.0*Math.PI/3.0) *
                        p.SeedRadius*p.SeedRadius*p.SeedRadius) /
                    (R*p.Temperature)

                if not (finite seed) || seed <= 0.0<mol> then
                    failwith "Invalid seed gas amount."

                let proposals =
                    if excess > 0.0<mol> then
                        poisson (
                            float (
                                p.NucleationIntensity *
                                electrodeArea u * dt))
                    else 0

                let affordable =
                    min (float proposals)
                        (floor (float (excess/seed)))

                let nucleated = int affordable
                let seedBin = binIndex p.SeedRadius

                if old.Counts[seedBin] > Int32.MaxValue-nucleated then
                    failwith "Bubble count overflow."

                let seedGas =
                    float nucleated*seed

                let totalCount =
                    (old.Counts |> Array.sumBy int64) +
                    int64 nucleated

                if totalCount > int64 maxEvents then
                    failwith
                        "Bubble population too large for exact stochastic detachment."

                let remainingExcess =
                    max 0.0<mol> (excess-seedGas)

                let supersaturation =
                    remainingExcess/cellVolume u

                for b in 0 .. bubbleBinUpper.Length-1 do
                    let count =
                        old.Counts[b] +
                        (if b = seedBin then nucleated else 0)

                    if count > 0 then
                        let gas =
                            old.Gas[b] +
                            (if b = seedBin then seedGas else 0.0<mol>)

                        let r =
                            radius p (gas/float count)

                        demand[b] <-
                            float (
                                float count*2.0*Math.PI *
                                r*r *
                                p.GrowthCoefficient *
                                supersaturation*dt)

                let mutable totalDemand = 0.0<mol>

                for b in 0 .. demand.Length-1 do
                    totalDemand <- totalDemand+demand[b] * 1.0<mol>

                if not (finite totalDemand) then
                    failwith "Non-finite bubble growth."

                let fraction =
                    if totalDemand > remainingExcess then
                        float (remainingExcess/totalDemand)
                    else
                        1.0

                let growth =
                    fraction*totalDemand

                let destinationBubble =
                    bubbles[nextEntity]

                if destinationBubble.Counts.Length <> bubbleBinUpper.Length ||
                   destinationBubble.Gas.Length <> bubbleBinUpper.Length then
                    failwith
                        "Destination bubble population has invalid bin counts."

                Array.Clear(destinationBubble.Counts)
                Array.Clear(destinationBubble.Gas)

                let mutable detached = old.Detached

                for b in 0 .. bubbleBinUpper.Length-1 do
                    let count =
                        old.Counts[b] +
                        (if b = seedBin then nucleated else 0)

                    if count > 0 then
                        let gas =
                            old.Gas[b] +
                            (if b = seedBin then seedGas else 0.0<mol>)

                        let gasPerBubble =
                            (gas+fraction*demand[b] * 1.0<mol>) /
                            float count

                        let mutable detachedCount = 0

                        if radius p gasPerBubble >= p.DetachmentRadius then
                            let chance =
                                probability p.DetachmentRate

                            for _ in 1 .. count do
                                if nextDouble() < chance then
                                    detachedCount <- detachedCount+1

                        detached <-
                            detached+float detachedCount*gasPerBubble

                        let remaining =
                            count-detachedCount

                        if remaining > 0 then
                            let target =
                                binIndex (radius p gasPerBubble)

                            if destinationBubble.Counts[target] >
                               Int32.MaxValue-remaining then
                                failwith "Bubble count overflow."

                            destinationBubble.Counts[target] <-
                                destinationBubble.Counts[target]+remaining

                            destinationBubble.Gas[target] <-
                                destinationBubble.Gas[target] +
                                float remaining*gasPerBubble

                amounts[gas][ni] <-
                    (dissolved-seedGas-growth)/cellLitres u

                bubbles[nextEntity] <- {
                    destinationBubble with
                        Detached = detached
                }

        let next_concentrations = (get<Concentrations> next_e)
        parallelFor 4 entities.Count (fun first last ->
            for ni in first .. last-1 do
                advance next_concentrations ni
        )

    /// Returns dissolved, attached and detached moles.
    let gasInventory si (tree:Octree<Entity>) =
        if si <> H2 && si <> O2 then
            invalidArg "si" "Expected H2 or O2."

        let tree_e = getId tree
        let leaves = get<FrozenLeaves> tree_e
        let entities = leaves.Entities
        // let _ = checkedSlice<Ci> entities

        let electrodes =
            Components.get<Electrode>()

        let bubbles =
            Components.get<SurfaceBubble>()

        use totals =
            new ThreadLocal<float[]>(
                (fun () -> Array.zeroCreate 3), true)

        let concentrations = (get<Concentrations> tree_e).c
        parallelFor 4 entities.Count (fun first last ->
            let local = totals.Value

            for ni in first .. last-1 do
                let entity = entities[ni]

                local[0] <-
                    local[0] +
                    float (
                        concentrations[si][ni] *
                        leaves.Litres[ni])

                if electrodes.Contains entity then
                    let electrode = electrodes[entity]

                    if (si = H2 && electrode.IsCathode) ||
                       (si = O2 && electrode.IsAnode) then
                        let b = bubbles[entity]

                        local[1] <-
                            local[1]+float (Array.sum b.Gas)

                        local[2] <-
                            local[2]+float b.Detached)

        let sum slot =
            totals.Values
            |> Seq.sumBy (fun local -> local[slot])
            |> (*) 1.0<mol>

        sum 0, sum 1, sum 2

    let normalGasVolume (amount:double<mol>) =
        if not (finite amount) then
            invalidArg "amount" "Gas amount must be finite."

        let normalTemperature = T
        let normalPressure = P

        amount*R*normalTemperature /
            normalPressure/cubicMetresPerLitre

module Print =
    let superscript (value:int) =
        let digits =
            [|'⁰'; '¹'; '²'; '³'; '⁴'; '⁵'; '⁶'; '⁷'; '⁸'; '⁹'|]

        string value
        |> Seq.map (fun c ->
            if c = '-' then '⁻'
            else digits[int c-int '0'])
        |> Seq.toArray
        |> System.String

    let formatPower (value:float) =
        if value = 0.0 || not (Double.IsFinite value) then
            value.ToString(
                "G6", Globalization.CultureInfo.InvariantCulture)
        else
            let exponent =
                int (floor (log10 (abs value)))

            let mantissa =
                value/10.0**float exponent

            let formattedMantissa =
                mantissa.ToString(
                    "0.###",
                    Globalization.CultureInfo.InvariantCulture)

            $"{formattedMantissa} × 10{superscript exponent}"

    let header (mesh:Octree<Entity>) (next:Octree<Entity>) =
        printfn
            "tree_t leaves: %d; tree_t+1 leaves: %d"
            (mesh.GetCount())
            (next.GetCount())

        printfn
            "Gas amounts are in mol; H2 net volume is in litres at %g°C and %gatm."
            (Solver.T-273.15<K>)
            (Solver.P/101325.0<Pa>)

        printfn
            "%12s | %16s | %16s | %16s | %16s | %16s | %16s | %16s"
            "Time (min)"
            "H2 dissolved"
            "H2 attached"
            "H2 detached"
            "H2 total (mol)"
            "O2 attached"
            "O2 detached"
            "H2(gas) total L"

        printfn "%s" (String.replicate 145 "-")

