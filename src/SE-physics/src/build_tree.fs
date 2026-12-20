namespace SE.Physics
open System
open System.Numerics
open FSharp.Data.UnitSystems.SI.UnitSymbols
open SE.ECS
open SE.Spatial.OctreeFlatten
open SE.Physics
open SE.Physics.Solver
open SE.Physics.Print

module ECS_Numerical =

    let components_span<'T> (ids:Entities) =
        let T = Components.slice<'T>(ids)
        Memory<'T>() // ArraySegnment

    type [<Struct>] Index = {idx:int}

    
    // Run only after all geometry has been inserted. This creates fresh ECS
    // state for the final leaves and validates the resulting topology.
    let initializeTree_old (tree: Octree<Entity>) =
        tree.Iter (fun t i ->
            let u = t[i]
            let e =
                entity()
                |> set {phi = 0.0<V>}
                |> set {di = 1e-9<m^2/s>}
                |> set {c = [|0.0<mol/L>; 0.0<mol/L>; 0.5<mol/L>; 0.5<mol/L>; 55.6<mol/L>|]}
                |> set {r = Array.zeroCreate<double<mol/(L s)>> Species}

            if u.v_min.Y = tree.Root.v_min.Y then
                e |> set Anode |> set (emptyBubble ()) |> ignore
        
            if u.v_max.Y = tree.Root.v_max.Y then
                e |> set Cathode |> set (emptyBubble ()) |> ignore
        
            t[i].value <- e
        )
        // validateState tree


    // Run only after all geometry has been inserted. This creates fresh ECS
    // state for the final leaves and validates the resulting topology.
    /// Let Octree build the vectors !!!
    let initializeTree name (tree: Octree<Entity>) =
        let mutable idx = 0
        tree.Iter (fun t ni ->
            let u = t[ni]
            let e =
                entity()
                |> set {phi = 0.0<V>}
                |> set {di = 1e-9<m^2/s>}
                |> set {v_min = u.v_min; v_max = u.v_max}
                |> set {idx = idx}  // each leaf stored its index to acces its Concentation and Rates from the arrays
                // |> set Electrolyte
                // |> set {c = [|0.0<mol/L>; 0.0<mol/L>; 0.5<mol/L>; 0.5<mol/L>; 55.6<mol/L>|]}
                // |> set {r = Array.zeroCreate<double<mol/(L s)>> Species}
            idx <- idx + 1
            
            if u.v_min.Z = tree.Root.v_min.Z then
                e |> set Anode |> set (emptyBubble ()) |> ignore
        
            if u.v_max.Z = tree.Root.v_max.Z then
                e |> set Cathode |> set (emptyBubble ()) |> ignore
        
            t[i].value <- e
        )
        Solver.validateState tree

        let ids = tree.GetValues()
        let N = ids.Length
        let concetrations = Array.init species (fun i -> Array.zeroCreate<double> N)
        let rates = Array.init species (fun i -> Array.zeroCreate<double> N)
        let (faces) = buildFaces()

        singleton name
        |> set (tree.GetValues())  // leaf ids
        |> set (buildFaces())      // build faces once - since it is frozen
        |> set {Concentrations = concentrations}
        |> set {Rates = rates}


    let step (tree: Entity) =
        let concentations = get<Concentrasions> tree
        let cH2 = concentrations[H2]
        let cO2 = concentrations[O2]
        let cOH = concentrations[OH]

        let rates = get<Rates> tree
        let rH2 = rates[H2]
        let rO2 = rates[O2]
        let rH2O = rates[H2O]

        let mp = MemoryPool<double>.Shared
        use m0 = mp.Rent n
        let s0 = m0.Span.Slice(0,n)

        // or
        use n0 = NativeArray<double>.rent n
        use n1 = NativeArray<double>.rent n
        use n2 = NativeArray<double>.rent n
        use n3 = NativeArray<double>.rent n

        // replace all the solver equations with Span<double> instead of Memory<double> or double[]

        
    // type [<Struct>] Ri = {idx:int}
    // type [<Struct>] Ci = {idx:int}

    let concetration si e =
        let c = Components.get<Concentrations>()
        let i = c[e]
        si * N + i
        
    let reaction_rates si e =
        let r = Components.get<ReactionRates>()
        let i = r[e]
        si * N + i
