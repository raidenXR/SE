open System
open System.Numerics
open SE.ECS

open BenchmarkDotNet.Attributes
open BenchmarkDotNet.Running
open BenchmarkDotNet.Jobs
open FSharp.Data.UnitSystems.SI

type [<Struct>] Position = Position of Vector3
type [<Struct>] Velocity = Velocity of Vector3
type [<Struct>] Rotation = Rotation of float
type [<Struct>] Temperature = Temperature of float
type [<Struct>] TemperaturT = {temp:float}

type [<Struct>] ValueFlag = struct end


[<SimpleJob>]
type Benchmarks() =
    let _size = 1000
    let float_array = Array.zeroCreate<float> (_size)
    let mutable ids: Entity[] = null
    let mutable indices: int[] = Array.init 100 (fun i -> i)
    do
        Components.clearAll ()
        Entity.reset()
        for i in 0.._size - 1 do
            let A = 
                entity()
                |> set 300.0
                |> set {temp = 300.0}
                |> set (Temperature 300.0)
                |> Entity.add<ValueFlag>
                |> set false

            let B =
                entity()
                |> Entity.set (Vector3.UnitY)

            relate A B (ValueFlag())

        for i in 0..100 do
            entity()
            |> set 300.0f
            |> set 10
            |> set (Temperature 300.0)
            |> Entity.add<ValueFlag>
            |> set true
            |> set (Rotation 0.5)
            |> ignore

        for i in 0..10 do
            entity()
            |> Entity.add<ValueFlag>
            |> set 80u
            |> set true
            |> set (Rotation 0.5)
            |> ignore

        let comp = Components.get<TemperaturT>()
        ids <- comp.Entities.ToArray()        
        Random.Shared.Shuffle(ids)
        ids <- ids[0..400]
        Random.Shared.Shuffle(indices)

    
    // [<Params(100, 1000)>]
    // member val size = 0 with get, set
    
    [<Benchmark>]
    member this.components () =
        let components = Components.get<float>()
        // let idx_a = Random.Shared.Next(0, components.Count / 2)
        // let idx_b = Random.Shared.Next(2 + components.Count / 2, components.Count - 6) + 5
        let idx_a = 30
        let idx_b = 960
        let ents = components.Entities.Slice(idx_a, idx_b - idx_a)
        for e in ents do
            ignore components[e]
        ()
    
    [<Benchmark>]
    member this.components_as_span () =
        let components = Components.get<float>()
        // let idx_a = Random.Shared.Next(0, components.Count / 2)
        // let idx_b = Random.Shared.Next(2 + components.Count / 2, components.Count - 6) + 5
        let idx_a = 30
        let idx_b = 960
        let e = components.Entities.Slice(idx_a, idx_b - idx_a)
        let s = components.AsSpan(e)
        for i in s do
            ignore i
        ()
    
    [<Benchmark>]
    member this.contains_random_access () =
        let components = Components.get<TemperaturT>()
        // let idx = Random.Shared.Next(components.Count)
        // let e  = components.Entities[idx]        
        for e in ids do
            components.Contains(e) |> ignore        

    [<Benchmark>]
    member this.components_random_access () =
        let components = Components.get<TemperaturT>()
        // let idx = Random.Shared.Next(components.Count)
        // let e  = components.Entities[idx]        
        for e in ids do
            components[e] |> ignore        

    [<Benchmark>]
    member this.has_random_access () =
        for e in ids do
            Entity.has<TemperaturT> e |> ignore        

    [<Benchmark>]
    member this.get_random_access () =
        for e in ids do
            Entity.get<TemperaturT> e |> ignore        

    [<Benchmark>]
    member this.tryGet_random_access () =
        for e in ids do
            match Entity.tryGet<TemperaturT> e with
            | ValueSome t -> t |> ignore
            | ValueNone -> ()

    [<Benchmark>]
    member this.relation_has_out () =
        let components = Components.get<float>()
        // let idx = Random.Shared.Next(components.Count)
        // let e  = components.Entities[idx]
        for e in ids.AsSpan(0,100) do
            Relation.has<ValueFlag> Out e |> ignore
        
    [<Benchmark>]
    member this.relation_has_in () =
        let components = Components.get<Vector3>()
        // let idx = Random.Shared.Next(components.Count)
        // let e  = components.Entities[idx]
        for e in ids.AsSpan(0,100) do
            Relation.has<ValueFlag> In e |> ignore
        
    [<Benchmark>]
    member this.relation_get_item () =
        let components_a = Components.get<float>().Entities
        let components_b = Components.get<Vector3>().Entities
        let count = min components_a.Count components_b.Count
        // let idx = Random.Shared.Next(count)
        // let a  = components_a.Entities[idx]
        // let b  = components_b.Entities[idx]
        // Relation.value<ValueFlag> a b |> ignore
        for i in indices do
            let a = components_a[i]
            let b = components_b[i]
            Relation.value<ValueFlag> a b |> ignore
        
    [<Benchmark>]
    member this.Queries1 () =
        let q2 = query [typeof<ValueFlag>]
        ()

    [<Benchmark>]
    member this.Queries2 () =
        let q1 = query [typeof<bool>; typeof<Rotation>]
        ()
        
    [<Benchmark>]
    member this.Queries3 () =
        let q0 = query [typeof<Temperature>; typeof<bool>; typeof<ValueFlag>]
        ()
    
    [<Benchmark>]
    member this.Queries4 () =
        let q0 = query [typeof<Temperature>; typeof<double>; typeof<ValueFlag>; typeof<TemperaturT>]
        ()
    

        // for i in 0..10 do
        //     entity ()
        //     |> Entity.set (Position (Vector3(0.0f, 0.4f, 0.5f)))
        //     |> Entity.set (Velocity (Vector3(5f, 6f, 7f)))
        //     |> Entity.set (Temperature 90.0)
        //     |> ignore      

        // for i in 0..100 do
        //     entity ()
        //     |> Entity.set (Position (Vector3(0.0f, 0.4f, 0.5f)))
        //     |> Entity.set (Velocity (Vector3(5f, 6f, 7f)))
        //     |> ignore      

        
        // for i in 0..1000 do
        //     entity ()
        //     |> Entity.set (Temperature 90.0)
        //     |> ignore      

        // for i in 0..100 do
        //     entity ()
        //     |> Entity.set (Rotation 90.0)
        //     |> ignore      
            
        // let q0 = query [typeof<Temperature>]
        // let q1 = query [typeof<bool>; typeof<ValueFlag>]
        // let q2 = query [typeof<Rotation>]
        () // return unit
        
    // [<Benchmark>]
    // member this.RegularArray () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     for i in 0..float_array.Length - 1 do
    //         float_array[i] <- float_array[i] + r 

    // [<Benchmark>]
    // member this.ComputePrimitive () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<float>()
    //     let entries = components.Entries
    //     let entities = components.Entities
    //     for e in entities do
    //         let x = &components[e]
    //         x <- x + r

    // [<Benchmark>]
    // member this.ComputePrimitiveiSequential () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<float>()
    //     let entries = components.Entries
    //     let entities = components.Entities
    //     for i in 0..entries.Length - 1 do
    //         let x = &entries[i]
    //         x <- x + r
            
    // [<Benchmark>]
    // member this.ComputeRecord () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<TemperaturT>()
    //     let entries = components.Entries
    //     let entities = components.Entities
    //     for e in entities do
    //         let x = &components[e]
    //         x <- {temp = x.temp + r}

    // [<Benchmark>]
    // member this.ComputeRecordSequential () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<TemperaturT>()
    //     let entries = components.Entries
    //     let entities = components.Entities
    //     for i in 0..entries.Length - 1 do
    //         let x = &entries[i]
    //         x <- {temp = x.temp + r}

    // [<Benchmark>]
    // member this.ComputeDURead () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<Temperature>()
    //     for e in components.Entities do
    //         let (Temperature x) = components[e]
    //         ignore x        

    // [<Benchmark>]
    // member this.ComputeDU () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<Temperature>()
    //     let entries = components.Entries
    //     let entities = components.Entities
    //     for e in entities do
    //         let x = &components[e]
    //         let (Temperature t) = x
    //         x <- Temperature (t + r)
            
    // [<Benchmark>]
    // member this.ComputeDUSequential () =
    //     let r = Random.Shared.NextDouble() * 10.0 - 5.0
    //     let components = Components.get<Temperature>()
    //     let entries = components.Entries
    //     let entities = components.Entities
    //     for i in 0..entries.Length - 1 do
    //         let x = &entries[i]
    //         let (Temperature t) = x
    //         x <- Temperature (t + r)

    // [<Benchmark>]
    // member this.CreateEntities () =
    //     for i in 0.._size - 1 do
    //         entity ()
    //         |> Entity.add<Position>
    //         |> Entity.add<Velocity>
    //         |> Entity.add<Temperature>
    //         |> ignore      
            

    // [<Benchmark>]
    // member this.SetEntities () =
    //     for i in 0.._size - 1 do
    //         entity ()
    //         |> Entity.set (Position (Vector3(0.0f, 0.4f, 0.5f)))
    //         |> Entity.set (Velocity (Vector3(5f, 6f, 7f)))
    //         |> Entity.set (Temperature 90.0)
    //         |> ignore      

    // [<Benchmark>]
    // member this.RunContains () =
    //     let tempT = Components.get<TemperaturT>()
    //     let ids = tempT.Entities
    //     let r = Random.Shared
    //     for i in 0.._size - 1 do
    //         let e = ids[r.Next(ids.Count - 1)]
    //         let mutable k = -1
    //         let b = tempT.Contains(e)
    //         ()


BenchmarkRunner.Run<Benchmarks>() |> ignore



