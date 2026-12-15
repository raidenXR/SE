namespace SE.ECS

open System
open System.Collections.Generic
open System.Numerics
open System.Threading
open System.Threading.Tasks
open System.Runtime.CompilerServices
open System.Runtime.InteropServices
open System.Runtime.InteropServices
open FSharp.NativeInterop

type Entity = uint32

type Entities = ArraySegment<Entity>

type EntityStorage = {
    mutable ids: array<Entity>
    mutable count: int
    mutable rebuild: bool
}

[<Struct>]
type RelationKind =
    | In
    | Out

[<Struct>]
type Trigger =
    | OnAdd
    | OnSet
    | OnUpdate
    | OnRemove
    | OnSort
    | OnIterate

[<Struct>]
type Phase =
    | OnLoad
    | PostLoad
    | PreUpdate
    | OnUpdate
    | PostUpdate
    | PreRender
    | OnRender
    | PostRender
    | OnValidate
    | PreStore
    | OnStore
    | OnExit
    | Free

        
/// Container for caching Entity ids set and iterating over
/// Acts as a Filter, for running over those filters systems etc
type Types = list<Type>

/// A system is a query combined with a callback. 
/// Systems can be either ran manually or ran as part of an ECS-managed main loop (see Pipeline)
type System = Types * (Entities -> unit)

/// Observers are similar to systems, in that they are queries that are combined with a callback. 
/// The difference between systems and observers is that systems are executed periodically for all matching entities, 
/// whereas observers are executed whenever a matching event occurs.
type Observer = Types * (Entities -> unit)


type IComponents =
    abstract Count: int
    abstract Capacity: int
    abstract Entities: Entities
    abstract Remove: Entity -> unit
    abstract Clear: unit -> unit
    abstract Contains: Entity -> bool
    abstract Sort: unit -> unit
    abstract PrintEntities: unit -> unit
    

/// Contairer class for storing components and entity ids
type Components<'T>(_ids:array<Entity>, _items:array<'T>) =
    let mutable count = if _ids = null then 0 else _ids.Length
    let mutable capacity = if _ids = null then 16 else _ids.Length
    let mutable ids = if _ids <> null then Array.copy _ids else Array.zeroCreate<Entity> capacity
    let mutable items = if _ids <> null then _items else Array.zeroCreate<'T> capacity

    // cache current
    // let mutable idx_current = -1
    // let mutable id_current = 0x00u

    // cache prev
    // let mutable idx_prev = -1
    // let mutable id_prev = 0x00u

    let idx_current = new ThreadLocal<int>(fun () -> -1)
    let id_current = new ThreadLocal<Entity>(fun () -> 0x00u)
    let idx_prev = new ThreadLocal<int>(fun () -> -1)
    let id_prev = new ThreadLocal<Entity>(fun () -> 0x00u)

    let first () = ids[0]
    
    let last () = ids[count - 1]

    let printEntities () =
        for id in Entities(ids, 0, count) do
            printf $"0x{id:X6}, "
        printfn ""

    // let linear_search a b id (idx:byref<int>) =
    //     let mutable i = a
    //     let mutable break' = false
    //     let mutable r = false
    //     while i < b && not break' do
    //         if ids[i] = id then
    //             break' <- true
    //             idx <- i
    //             r <- true
    //             idx_prev <- idx_current
    //             idx_current <- i
    //             id_prev <- id_current
    //             id_current <- id
    //         i <- i + 1
    //     r                

    // let rec binary_search a b id (idx:byref<int>) =
    //     let m = a + (b - a) / 2
    //     if id = ids[m] then
    //         idx <- m
    //         idx_prev <- idx_current
    //         idx_current <- m
    //         id_prev <- id_current
    //         id_current <- id
    //         true
    //     elif id < ids[m] && (b - a > 4) then binary_search a m id &idx
    //     elif id > ids[m] && (b - a > 4) then binary_search m b id &idx
    //     else linear_search a b id &idx
                
    let linear_search a b id (idx: byref<int>) =
        let mutable i = a
        let mutable break' = false
        let mutable r = false
        while i < b && not break' do
            if ids[i] = id then
                break' <- true
                idx <- i
                r <- true
                idx_prev.Value <- idx_current.Value
                idx_current.Value <- i
                id_prev.Value <- id_current.Value
                id_current.Value <- id
            i <- i + 1
        r

    let rec binary_search a b id (idx: byref<int>) =
        let m = a + (b - a) / 2
        if id = ids[m] then
            idx <- m
            idx_prev.Value <- idx_current.Value
            idx_current.Value <- m
            id_prev.Value <- id_current.Value
            id_current.Value <- id
            true
        elif id < ids[m] && (b - a > 4) then binary_search a m id &idx
        elif id > ids[m] && (b - a > 4) then binary_search m b id &idx
        else linear_search a b id &idx
                
    let resize () = 
        capacity <- capacity * 2
        Array.Resize(&ids, capacity)
        Array.Resize(&items, capacity)

    let sort () =
        for i = 0 to count - 2 do
            for j = i + 1 to count - 1 do                
                let a = ids[i]
                let b = ids[j]
                let c = items[i]
                let d = items[j]
                if a > b then
                    ids[i] <- b
                    ids[j] <- a
                    items[i] <- d
                    items[j] <- c 

    // /// apply binary search for the lookup
    // /// caches latest indices
    // let contains (id:Entity) (idx:byref<int>) =
    //     if count = 0 || id < first() || id > last() then 
    //         idx <- -1
    //         false
    //     elif idx_current <> - 1 && ids[idx_current] = id then
    //         idx <- idx_current
    //         true
    //     elif idx_current <> - 1 && ids[idx_current + 1] = id then
    //         idx_prev <- idx_current
    //         idx_current <- idx_current + 1
    //         id_prev <- id_current
    //         id_current <- id
    //         idx <- idx_current
    //         true
    //     elif idx_current > 1 && ids[idx_current - 1] = id then
    //         idx_prev <- idx_current
    //         idx_current <- idx_current - 1
    //         id_prev <- id_current
    //         id_current <- id
    //         idx <- idx_current
    //         true
    //     elif idx_current > 0 && count > 2 then
    //         let l = if idx - 1 < 0 then 0 else idx_prev - 1
    //         let r = if idx_current < count + 1 then idx_current + 1 else count - 1
    //         if ids[l] = id then
    //             idx <- l
    //             true
    //         elif ids[r] = id then
    //             idx <- r
    //             true
    //         elif count >= 8 then binary_search 0 count id &idx
    //         else linear_search 0 count id &idx            
    //     elif idx_prev <> - 1 && ids[idx_prev] = id then
    //         idx <- idx_prev
    //         true
    //     elif idx_prev > 0 && count > 2 then
    //         let l = if idx - 1 < 0 then 0 else idx_prev - 1
    //         let r = if idx_prev < count + 1 then idx_prev + 1 else count - 1
    //         if ids[l] = id then
    //             idx <- l 
    //             true
    //         elif ids[r] = id then
    //             idx <- r
    //             true
    //         elif count >= 8 then binary_search 0 count id &idx
    //         else linear_search 0 count id &idx            
    //     elif count >= 8 then binary_search 0 count id &idx
    //     else linear_search 0 count id &idx
                    
    /// apply binary search for the lookup
    /// caches latest indices
    let contains (id:Entity) (idx:byref<int>) =
        if count = 0 || id < first() || id > last() then 
            idx <- -1
            false
        elif idx_current.Value <> - 1 && ids[idx_current.Value] = id then
            idx <- idx_current.Value
            true
        elif idx_current.Value <> - 1 && ids[idx_current.Value + 1] = id then
            idx_prev.Value <- idx_current.Value
            idx_current.Value <- idx_current.Value + 1
            id_prev.Value <- id_current.Value
            id_current.Value <- id
            idx <- idx_current.Value
            true
        elif idx_current.Value > 1 && ids[idx_current.Value - 1] = id then
            idx_prev.Value <- idx_current.Value
            idx_current.Value <- idx_current.Value - 1
            id_prev.Value <- id_current.Value
            id_current.Value <- id
            idx <- idx_current.Value
            true
        elif idx_current.Value > 0 && count > 2 then
            let l = if idx - 1 < 0 then 0 else idx_prev.Value - 1
            let r = if idx_current.Value < count + 1 then idx_current.Value + 1 else count - 1
            if ids[l] = id then
                idx <- l
                true
            elif ids[r] = id then
                idx <- r
                true
            elif count >= 8 then binary_search 0 count id &idx
            else linear_search 0 count id &idx            
        elif idx_prev.Value <> - 1 && ids[idx_prev.Value] = id then
            idx <- idx_prev.Value
            true
        elif idx_prev.Value > 0 && count > 2 then
            let l = if idx - 1 < 0 then 0 else idx_prev.Value - 1
            let r = if idx_prev.Value < count + 1 then idx_prev.Value + 1 else count - 1
            if ids[l] = id then
                idx <- l 
                true
            elif ids[r] = id then
                idx <- r
                true
            elif count >= 8 then binary_search 0 count id &idx
            else linear_search 0 count id &idx            
        elif count >= 8 then binary_search 0 count id &idx
        else linear_search 0 count id &idx
                    
    // let cache_index2 (i:int) =
    //     idx_prev <- idx_current
    //     idx_current <- i
    //     id_prev <- id_current
    //     id_current <- ids[i]

    let cache_index2 (i: int) =
        idx_prev.Value <- idx_current.Value
        idx_current.Value <- i
        id_prev.Value <- id_current.Value
        id_current.Value <- ids[i]

    // let contains2 (id:Entity) (idx:byref<int>) =
    //     idx <- -1

    //     if count = 0 || id < ids[0] || id > ids[count - 1] then
    //         false
    //     else
    //         let mutable found = -1

    //         if idx_current >= 0 && idx_current < count && ids[idx_current] = id then
    //             found <- idx_current
    //         elif idx_current >= 0 && idx_current + 1 < count && ids[idx_current + 1] = id then
    //             found <- idx_current + 1
    //         elif idx_current > 0 && ids[idx_current - 1] = id then
    //             found <- idx_current - 1
    //         elif idx_prev >= 0 && idx_prev < count && ids[idx_prev] = id then
    //             found <- idx_prev
    //         elif count < 8 then
    //             let mutable i = 0
    //             while i < count && found = -1 do
    //                 if ids[i] = id then found <- i
    //                 i <- i + 1
    //         else
    //             let mutable low = 0
    //             let mutable high = count - 1
    //             while low <= high && found = -1 do
    //                 let mid = low + (high - low) / 2
    //                 if ids[mid] = id then
    //                     found <- mid
    //                 elif ids[mid] < id then
    //                     low <- mid + 1
    //                 else
    //                     high <- mid - 1

    //         if found < 0 then
    //             false
    //         else
    //             idx <- found
    //             if found <> idx_current then cache_index2 found
    //             true

    let contains2 (id:Entity) (idx:byref<int>) =
        idx <- -1

        if count = 0 || id < ids[0] || id > ids[count - 1] then
            false
        else
            let mutable found = -1

            if idx_current.Value >= 0 && idx_current.Value < count && ids[idx_current.Value] = id then
                found <- idx_current.Value
            elif idx_current.Value >= 0 && idx_current.Value + 1 < count && ids[idx_current.Value + 1] = id then
                found <- idx_current.Value + 1
            elif idx_current.Value > 0 && ids[idx_current.Value - 1] = id then
                found <- idx_current.Value - 1
            elif idx_prev.Value >= 0 && idx_prev.Value < count && ids[idx_prev.Value] = id then
                found <- idx_prev.Value
            elif count < 8 then
                let mutable i = 0
                while i < count && found = -1 do
                    if ids[i] = id then found <- i
                    i <- i + 1
            else
                let mutable low = 0
                let mutable high = count - 1
                while low <= high && found = -1 do
                    let mid = low + (high - low) / 2
                    if ids[mid] = id then
                        found <- mid
                    elif ids[mid] < id then
                        low <- mid + 1
                    else
                        high <- mid - 1

            if found < 0 then
                false
            else
                idx <- found
                if found <> idx_current.Value then cache_index2 found
                true

    let warning condition (str:string) =
        if condition then
            Console.ForegroundColor <- ConsoleColor.Red
            Console.WriteLine str
            Console.ForegroundColor <- ConsoleColor.White

    let append (id:Entity) (value:'T) = 
        // if capacity <= count + 1 then resize()
        warning (count < 0 || count >= capacity || ids.Length <= count || items.Length <= count) $"append failed: count: {count}, capacity: {capacity}, ids: {ids.Length}, items: {items.Length}"
        ids[count] <- id
        items[count] <- value
        count <- count + 1

    let backward n = 
        for i = n to count - 2 do
            ids[i] <- ids[i + 1]
            items[i] <- items[i + 1]

    let backward_slice n l =
        for i=n to count-l-1 do
            ids[i] <- ids[i+l]
            items[i] <- items[i+l]

    let forward n = 
        for i = count - 1 to n do
            ids[i + 1] <- ids[i]
            items[i + 1] <- items[i]

    let forward_slice n l = 
        for i = count-l-1 to n do
            ids[i + l] <- ids[i]
            items[i + l] <- items[i]

    // let remove (id:Entity) =
    //     let mutable i = -1
    //     if contains id &i then
    //         backward i
    //         count <- count - 1
    //         idx_current <- -1
    //         idx_prev <- -1
    //         id_prev <- 0x00u
    //         id_current <- 0x00u

    let remove (id: Entity) =
        let mutable i = -1
        if contains id &i then
            backward i
            count <- count - 1
            idx_current.Value <- -1
            idx_prev.Value <- -1
            id_prev.Value <- 0x00u
            id_current.Value <- 0x00u


    // let remove_slice (q:Entities) =
    //     let mutable i = -1
    //     if contains q[0] &i then
    //         backward_slice i q.Count
    //         count <- count - 1
    //         idx_current <- -1
    //         idx_prev <- -1
    //         id_prev <- 0x00u
    //         id_current <- 0x00u            
    // 
    let remove_slice (q:Entities) =
        let mutable i = -1
        if contains q[0] &i then
            backward_slice i q.Count
            count <- count - 1
            idx_current.Value <- -1
            idx_prev.Value <- -1
            id_prev.Value <- 0x00u
            id_current.Value <- 0x00u            
        

    let clear () = count <- 0        


    new() = new Components<'T>(null,null)

    interface IComponents with
        member this.Count with get() = count
        member this.Capacity with get() = capacity
        member this.Entities with get() = Entities(ids, 0, count)
        member this.Remove (id:Entity) = remove id
        member this.Clear () = clear ()
        member this.Contains (id:Entity) = 
            let mutable i = 0
            contains id &i
        member this.Sort () = sort ()
        member this.PrintEntities () = printEntities ()

    /// inserts a new entry in the container
    member this.Insert (id:Entity) =
        if count + 1 >= capacity then 
            resize ()
        if count = 0 || id > last() then 
            ids[count] <- id
            count <- count + 1 
        elif id < first() then
            forward 1
            ids[0] <- id
            count <- count + 1
        else
            let mutable i = -1
            if contains id &i then
                forward i
                ids[i] <- id
                count <- count + 1

    /// appends a new entry in the container
    member this.Add (id:Entity, value:'T) =
        if count + 1 >= capacity then 
            resize ()
        if count = 0 || id > last() then 
            append id value 
        elif id < first() then
            forward 1
            ids[0] <- id
            items[0] <- value
            count <- count + 1
        else
            let mutable i = -1
            if contains id &i then
                forward i
                ids[i] <- id
                items[i] <- value
                count <- count + 1
            

    /// removes the specified entry from the container
    member this.Remove (id:Entity) =
        remove id

    /// checks whether it contains the specified entry
    member this.Contains (id:Entity) =
        let mutable i = -1
        contains id &i

    /// ensures that the ids and items are sorted accordingly
    member this.Sort () = sort ()
    
    member this.Item
        with get(id:Entity) =
            // if id_current = id && idx_current > -1 then
            //     &items[idx_current]
            if id_current.Value = id && idx_current.Value > -1 then
                &items[idx_current.Value]
            else
                let mutable i = -1
                match contains id &i with
                | false -> 
                    // #if DEBUG
                    let s = $"0x{id:X6}"
                    Console.ForegroundColor <- ConsoleColor.Red
                    printfn $"Component<{typeof<'T>.Name}> Does not contain this Entity: {s}"
                    // printEntities ()
                    Console.ForegroundColor <- ConsoleColor.White
                    failwith "components[idx] failed"
                    // #endif
                    &items[0]
                | true -> 
                    &items[i]
                   
    member this.Get2
        with get(id:Entity) =
            // if id_current = id && idx_current > -1 then
            //     &items[idx_current]
            if id_current.Value = id && idx_current.Value > -1 then
                &items[idx_current.Value]
            else
                let mutable i = -1
                match contains2 id &i with
                | false -> 
                    // #if DEBUG
                    let s = $"0x{id:X6}"
                    Console.ForegroundColor <- ConsoleColor.Red
                    printfn $"Component<{typeof<'T>.Name}> Does not contain this Entity: {s}"
                    // printEntities ()
                    Console.ForegroundColor <- ConsoleColor.White
                    failwith "components[idx] failed"
                    // #endif
                    &items[0]
                | true -> 
                    &items[i]
                
    /// returns the slices of the entities ids               
    member this.Entities with get() = Entities(ids, 0, count)

    /// returns the slice of the items
    member this.Entries with get() = Span(items, 0, count)

    /// gets the count of the ids and items in the container
    member this.Count with get() = count

    /// clears the container, it simply zeros the contaner buffer. It does not destroy any entities ids
    member this.Clear() = clear ()

    /// returns the range of two entities as a slice
    member this.Range(e0:Entity, e1:Entity) =
        let mutable a = -1
        let mutable b = -1
        if (contains e0 &a) && (contains e1 &b) then
            let a' = min a b
            let b' = max a b 
            items.AsSpan(a', b' - a')
        else
            items.AsSpan(0,0)

    /// checks the first and last value of the query if matches the underlying segment of the
    /// container and returns the items as a slice.
    /// assumes the entities are continuous, use only is specific circumstances that you want to force sequential access
    /// of items, and your are definitely sure about the layout, that matches the query
    member this.AsSpan(q:Entities) =
        if q.Count = 0 || count < q.Count then Span(items,0,0)
        else
            let q_count = q.Count
            let a = q[0]
            let n = q[q_count - 1]
            let mutable i = -1
            match contains q[0] &i with
            | true -> if n = ids[i + q_count - 1] then Span(items,i,q_count) else Span(items,0,0)
            | false -> Span(items,i,0)
            // let mutable b = contains q[0] &i
            // b <- b && (n = ids[i + q_count - 1])     // skip the SequenceEquals for performance,  NOT ROBUST !!!
            // if b then
            //     let a_span = Span(ids, i, q_count)
            //     let b_span = Span(q.Array, q.Offset, q.Count)
            //     b <- a_span.SequenceEqual(b_span)
            // if b then Span(items, i, q_count) else Span(items, 0, 0)


/// Components manager
module Components =
    let mutable components_table = new Dictionary<Type,IComponents>()

    /// check is storage for 'T is available and return instance.
    /// If storage is not available, create a new storage for type 'T
    let get<'T> () =
        if not (components_table.ContainsKey(typeof<'T>)) then
            let pool = Components<'T>()
            components_table.Add(typeof<'T>, pool :> IComponents)
            pool
        else
            components_table[typeof<'T>] :?> Components<'T>

    /// function as a shortcut to Components.get<T>.Entries
    let span<'T> () =
        let _components = get<'T>()
        _components.Entries

    /// function as a shortcut to Components.get<T>.Range
    let range<'T> e0 e1 = 
        let _components = get<'T>()
        _components.Range(e0, e1)

    /// function as a shortcut to Components.get<T>.AsSpan (entities)
    /// Ensures that entities are continuous at entries
    let slice<'T> (entities:Entities) =
        let _components = get<'T>()
        let _span = _components.AsSpan(entities)
        if _components.Count = 0 then failwith "components.Count is empty (= 0)"
        if _span.Length = 0 then failwith "entities are not continuous at Components<T>"
        _span

    /// returns the enties Slice for the type T' of Components 
    let entities (t':Type) =
        match components_table.ContainsKey t' with
        | true ->
            components_table[t'].Entities
        | false ->
            Console.ForegroundColor <- ConsoleColor.Red
            printfn "components_table.Key len: %d" (components_table.Count)
            for t in components_table.Keys do
                printfn "%s" (t.Name)
            Console.ForegroundColor <- ConsoleColor.White
            failwith $"Components does not contain {t'.Name}"

    /// removes all the components
    let clearAll () =
        for components in components_table.Values do
            components.Clear()


    /// Initializes a new Components instance from buffers
    let init (ids:array<Entity>) (items:array<'T>) =
        if ids = null || items = null then failwith "WARNING: ids and items must not be null"
        if ids.Length <> items.Length then failwith "WARNING: ids and items must have the same .Lenght"
        if components_table.ContainsKey(typeof<'T>) then failwith $"{typeof<Components<'T>>.Name} already exists!!"
        let pool = Components<'T>(ids,items)
        components_table.Add(typeof<'T>, pool :> IComponents)


type IRelations =
    abstract Count: int
    abstract Remove: Entity * Entity -> unit
    abstract Clear: unit -> unit
    abstract Contains: Entity * Entity -> bool
    abstract Has: RelationKind * Entity -> bool
    abstract Get: RelationKind * Entity -> Entity

/// Storage for relations, akin to Components
type Relations<'T>() =
    let mutable count = 0
    let mutable capacity = 16
    let mutable items = Array.zeroCreate<'T> capacity
    let mutable lhs_ids = Array.zeroCreate<Entity> capacity
    let mutable rhs_ids = Array.zeroCreate<Entity> capacity

    // cache current
    let mutable idx_current = -1
    let mutable lhs_current: Entity = 0x00u
    let mutable rhs_current: Entity = 0x00u

    // cache previous
    let mutable idx_prev = -1
    let mutable lhs_prev: Entity = 0x00u
    let mutable rhs_prev: Entity = 0x00u

    
    let cache (i:int) = 
        idx_prev <- idx_current
        lhs_prev <- lhs_current
        rhs_prev <- rhs_current
        idx_current <- i
        lhs_current <- lhs_ids[i]
        rhs_current <- rhs_ids[i]

    let resize () =  
        capacity <- capacity * 2
        Array.Resize(&items, capacity)
        Array.Resize(&rhs_ids, capacity)
        Array.Resize(&lhs_ids, capacity)

    let append (a:Entity) (b:Entity) (value:'T) =        
        items[count] <- value
        lhs_ids[count] <- a
        rhs_ids[count] <- b
        count <- count + 1

    let clear () = count <- 0


    let has_linear (ids:Span<Entity>) (id:Entity) (i:byref<int>) =
        let count = ids.Length
        let mutable j = 0
        let mutable r = false
        while j < count && not r do
            r <- ids[j] = id
            j <- if r then j else j + 1
        i <- i + j
        r

    let has_linear_SIMD (ids:Span<Entity>) (id:Entity) (k:byref<int>) =
        let size_t = Vector<Entity>.Count
        let count = ids.Length / size_t
        let p = &MemoryMarshal.GetReference(ids)
        // let p = &ids.GetPinnableReference()

        let d = Vector<Entity>(id)
        let mutable i = 0
        let mutable r = false
        while i < count && not r do
            let v = Unsafe.As<Entity,Vector<Entity>>(&Unsafe.Add(&p, i*size_t))
            r <- Vector.EqualsAny(v,d)
            i <- if r then i else i + 1
        i <- i * size_t
        // if i >= ids.Length then failwith $"ids.len: {ids.Length}, and idx: {i}"
        match has_linear (ids.Slice(i)) id &i with
        | true  -> k <- i; true
        | false -> k <- -1; false 
        


    /// linear search for relation - caches the result
    let has (kind:RelationKind) (id:Entity) =
        match kind with
        | Out ->
            if idx_current >= 1 && idx_current - 1 < count && lhs_ids[idx_current - 1] = id then
                cache (idx_current - 1)
                true            
            elif lhs_current = id then
                true
            elif idx_current >= 0 && idx_current + 1 < count && lhs_ids[idx_current + 1] = id then
                cache (idx_current + 1)
                true
            else
                let mutable i = -1
                match has_linear_SIMD (Span(lhs_ids, 0, count)) id &i with
                | true -> cache i; true
                | false -> false
        
        | In -> 
            if idx_current >= 1 && idx_current - 1 < count && rhs_ids[idx_current - 1] = id then
                cache (idx_current - 1)
                true            
            elif rhs_current = id then
                true
            elif idx_current >= 0 && idx_current + 1 < count && rhs_ids[idx_current + 1] = id then
                cache (idx_current + 1)
                true
            else
                let mutable i = -1
                match has_linear_SIMD (Span(rhs_ids, 0, count)) id &i with
                | true -> cache i; true
                | false -> false


    /// linear search for pairs - caches the result
    let contains (a:Entity) (b:Entity) =
        // (has Out a) && (lhs_current = b)
        (has Out a) && (has In b)
        
    let remove (a:Entity) (b:Entity) =
        if contains a b then
            items[idx_current] <- items[count - 1]
            lhs_ids[idx_current] <- lhs_ids[count - 1]
            rhs_ids[idx_current] <- rhs_ids[count - 1]
            count <- count - 1        
            idx_current <- -1

    let get (kind:RelationKind) (id:Entity) =
        if has kind id then
            match kind with
            | Out -> rhs_current
            | In  -> lhs_current
        else
            match kind with
            | Out -> failwith $"0x{0:X6}: no Out relation exists"
            | In  -> failwith $"0x{0:X6}: no In relation exists"            
               

    let relations (kind:RelationKind) =
        match kind with
        | Out -> Entities(rhs_ids, 0, count)
        | In -> Entities(lhs_ids, 0, count)


    let of_value (kind:RelationKind) (e:Entity) value (eq_fn) =
        let mutable i = -1

        let search e value (ids:Entity[]) =
            let mutable b = false
            while i < count && not b do
                i <- i + 1
                b <- ids[i] = e && (eq_fn items[i] value)
            b
        
        match kind with
        | Out ->
            if (search e value lhs_ids) then rhs_ids[i]
            else failwith $"0x{0:X6}: no Out relation exists with that value"

        | In ->
            if (search e value rhs_ids) then lhs_ids[i]
            else failwith $"0x{0:X6}: no In relation exists with that value"


    interface IRelations with
        member this.Count with get() = count
        member this.Remove (a:Entity, b:Entity) = remove a b        
        member this.Clear () = clear ()
        member this.Contains (a:Entity, b:Entity) = contains a b        
        member this.Has (kind:RelationKind, e:Entity) = has kind e
        member this.Get (kind:RelationKind, e:Entity) = get kind e
        

    member this.Add (a:Entity, b:Entity, value:'T) =
        if count + 1 >= capacity then resize ()
        append a b value

    member this.Count () = count
    member this.Remove (a:Entity, b:Entity) = remove a b
    member this.Clear () = clear ()
    member this.Has (e:Entity, kind:RelationKind) = has kind e
    member this.Get (e:Entity, kind:RelationKind) = get kind e
    member this.Relations (kind:RelationKind) = relations kind
    member this.Contains (a:Entity, b:Entity) = contains a b        
    member this.OfValue (e:Entity, kind:RelationKind, value:'T) eq_fn = of_value kind e value eq_fn
        
    member this.Item with get(a:Entity, b:Entity) =
        match contains a b with
        | true  -> items[idx_current]            
        | false -> failwith "relations does not contain this pair"
        
    member this.PrintContent () =
        for i in 0..count - 1 do
            let lhs = lhs_ids[i]
            let rhs = rhs_ids[i]
            let s_lhs = $"0x{lhs:X6}"
            let s_rhs = $"0x{rhs:X6}"
            printfn "(%s, %s): %A" s_lhs s_rhs items[i] 
    

module Relation =
    let mutable relations_table = new Dictionary<Type,IRelations>(16)

    /// gets the relation data structure based on its type T
    let from_storage<'T> () =
        if not (relations_table.ContainsKey(typeof<'T>)) then
            let pool = Relations<'T>()
            relations_table.Add(typeof<'T>, pool :> IRelations)
            pool
        else
            relations_table[typeof<'T>] :?> Relations<'T>

    /// create a relation between pair (a,b)
    let create<'T> (a:Entity) (b:Entity) (relation:'T) =
        let relations = from_storage<'T>()
        relations.Add(a, b, relation)

    /// remove the relation of (a,b)
    let destroy<'T> (a:Entity) (b:Entity) = 
        let relations = from_storage<'T>()
        relations.Remove(a,b)

    /// checks whether a relation between a and b exists.
    /// Whether it is (a,b) or (b,a)
    let exists<'T> (a:Entity) (b:Entity) =
        let relations = from_storage<'T>()
        relations.Contains(a,b) || relations.Contains(b,a)

    /// returns the relation component for the pair (a,b) if it exists
    let value<'T> (a:Entity) (b:Entity) =
        let relations = from_storage<'T>()
        relations[a,b]        

    /// ckecks whether the entity is assigned in any relation of kind
    let has<'T> (kind:RelationKind) (e:Entity) =
        let relations = from_storage<'T>()
        relations.Has(e, kind)

    /// returns the entity that the target entity has a relation with
    let get<'T> (kind:RelationKind) (e:Entity) :Entity =
        let relations = from_storage<'T>()
        relations.Get(e, kind)

    /// returns the entity that the target entity has a relation with, otherwise return ValueNone
    let getIf<'T> (kind:RelationKind) (e:Entity) :ValueOption<Entity> =
        let relations = from_storage<'T>()
        if relations.Has(e,kind) then ValueSome(relations.Get(e,kind)) else ValueNone

    /// gets relations of kind for the specified type 'T
    let relations<'T> (kind:RelationKind) =
        let relations = from_storage<'T>()
        relations.Relations(kind)

    /// get relation for entity based on specific value of the relation
    let ofValue<'T> kind e value eq_fn =
        let relations = from_storage<'T>()
        relations.OfValue(e,kind,value) eq_fn


module Queries =            
    let queries = new Dictionary<Types,EntityStorage>(16)
    let entities = System.Buffers.ArrayPool<Entity>.Create()    

    let private warning (condition:bool) (str:string) =
        if condition then
            Console.ForegroundColor <- ConsoleColor.Yellow
            Console.WriteLine str
            Console.ForegroundColor <- ConsoleColor.White

    let private max_len (types:Types) =
        let mutable n = 1
        for t in types do 
            match Components.components_table.ContainsKey t with
            | true ->
                let c = Components.components_table[t]
                n <- max n c.Count
            | false ->
                warning true ($"{t} is not assigned in Components<'T>")
        n

    let private sort (ent_storage:EntityStorage) =
        let ids = ent_storage.ids
        let n = ent_storage.count
        for i = 0 to n - 2 do
            for j = i + 1 to n - 1 do
                let a = ids[i]
                let b = ids[j]
                if a > b then
                    ids[j] <- a
                    ids[i] <- b

    let private resize (ent_storage:EntityStorage) =
        Array.Resize(&ent_storage.ids, ent_storage.ids.Length * 2)

    let private copyTo (slice:Entities) (buffer:array<Entity>) =
        for i = 0 to slice.Count - 1 do
            buffer[i] <- slice[i]

    /// writes over a buffer the common ids between two Entities array segments
    let intersect (a:Entities) (b:Entities) (buffer:array<Entity>) =        
        if a.Count = 0 || b.Count = 0 then
            Entities()
        elif a[a.Count - 1] < b[0] || b[b.Count - 1] < a[0] then 
            warning (a.Count = 0 || b.Count = 0) (sprintf"intersect failed a.Count: %d, b.Count: %d" a.Count b.Count)
            Entities()
        else
            let mutable i = 0
            let mutable j = 0
            let mutable n = 0
            while i < a.Count && j < b.Count do
                if a[i] = b[j] then
                    buffer[n] <- a[i] 
                    i <- i + 1
                    j <- j + 1
                    n <- n + 1
                elif a[i] < b[j] then
                    i <- i + 1
                elif b[j] < a[i] then
                    j <- j + 1
            Entities(buffer, 0, n)


    let private build (types:Types) = 
        if types.Length > 1 then
            // printfn $"Query.build is running for key: {types}"
            match queries.ContainsKey types with
            | true -> 
                let len = max_len types
                let q = queries[types]
                if q.ids.Length < len then resize q
                let buffer = q.ids
                let temp = entities.Rent len
                let mutable b = intersect (Components.entities types[0]) (Components.entities types[1]) buffer
                let mutable n = b.Count
                for i = 2 to types.Length - 1 do
                    let s = intersect (Components.entities types[i]) (b) temp
                    copyTo s buffer 
                    n <- s.Count
                    // printfn "[%d] segment.count: %d" i s.Count
                entities.Return(temp,true)
                queries[types].count <- n
                queries[types].rebuild <- false
            | false -> 
                let len = max_len types
                let buffer = entities.Rent len
                let temp = entities.Rent len
                let mutable b = intersect (Components.entities types[0]) (Components.entities types[1]) buffer
                let mutable n = b.Count
                for i = 2 to types.Length - 1 do
                    let s = intersect (Components.entities types[i]) (b) temp
                    copyTo s buffer         
                    n <- s.Count
                    // printfn "[%d] segment.count: %d" i s.Count
                entities.Return(temp,true)
                queries.Add (types,{ids = buffer; count = n; rebuild = false})            

    /// returns the entities Slice matching the types key
    let rec get (types:Types) =
        match types.Length with
        | 0 -> Entities()
        | 1 -> if (Components.components_table.ContainsKey types[0]) then (Components.entities types[0]) else Entities()
        | _ when queries.ContainsKey types ->
            let q = queries[types] 
            if q.rebuild then build types
            Entities(q.ids, 0, q.count)         
        | _ ->
            build types
            get types

    /// check whether all the components contain this id
    let contains (types:Types) (id:Entity) =
        let mutable r = true
        for t in types do
            let c = Components.components_table[t]
            r <- r && c.Contains id
        r

    
    /// checks all the mapped queries and adds the id to those queries that contain the id for 
    /// the rest of the types 
    let add (t':Type) (id:Entity) =
        if not (queries.ContainsKey ([t'])) then
            let ids = Components.components_table[t'].Entities
            queries.Add([t'], {ids = ids.Array; count = ids.Count; rebuild = false})
            
        // let mutable r = true
        for kvp in queries do
            let types = kvp.Key
            let ids = kvp.Value
            if List.contains t' types then
                queries[types].rebuild <- true

    /// checks all mapped queries and removes the id from those queries that hava the type t'
    let remove (t':Type) (id:Entity) =
        let mutable r = true
        for kvp in queries do
            let types = kvp.Key
            let ids = kvp.Value
            for t in types do
                r <- r || t = t'
            if r then 
                queries[types].rebuild <- true
            
            
module Singletons =
    let private objects = System.Collections.Concurrent.ConcurrentDictionary<Type,Object>()

    let set<'T> (t:'T) =
        match objects.TryAdd(typeof<'T>, t) with
        | true -> ()
        | false -> objects[typeof<'T>] <- t

    let get<'T> () =
        let mutable v: Object = null
        match objects.TryGetValue(typeof<'T>, &v) with
        | true -> v :?> 'T
        | false -> failwith $"Singletons does not contain tupe: {typeof<'T>.Name}"


/// Systems manager              
module Systems = 
    let on_load     = ResizeArray<System>()
    let post_load   = ResizeArray<System>()
    let pre_update  = ResizeArray<System>()
    let on_update   = ResizeArray<System>()
    let post_update = ResizeArray<System>()
    let pre_render   = ResizeArray<System>()
    let on_render   = ResizeArray<System>()
    let post_render   = ResizeArray<System>()
    let on_validate = ResizeArray<System>()
    let pre_store   = ResizeArray<System>()
    let on_store    = ResizeArray<System>()
    let on_exit     = ResizeArray<System>()

    let mutable private running = true
    let mutable private updating = true

    /// creates a new system and assigns at a specific Phase
    let add (phase:Phase) (types:Types) (fn:Entities -> unit) =
        // Queries.build types
        match phase with
        | OnLoad    -> on_load.Add (types,fn)
        | PostLoad  -> post_load.Add (types,fn)
        | PreUpdate -> pre_update.Add (types,fn)
        | Phase.OnUpdate -> on_update.Add (types,fn)
        | PreRender   -> pre_render.Add (types,fn)
        | OnRender   -> on_render.Add (types,fn)
        | PostRender -> post_render.Add (types,fn)
        | OnValidate -> on_validate.Add (types,fn)
        | PostUpdate -> post_update.Add (types,fn)
        | PreStore   -> pre_update.Add (types,fn)
        | OnStore    -> on_store.Add (types,fn)
        | OnExit     -> on_exit.Add (types,fn)
        | Free       -> ()


    /// quits running the systems, this breaks the update loop and exits with the OnExit systems
    let quit () = running <- false

    /// ingores the OnUpdate systems. On loop, only the rendering systems will run
    let pause () = updating <- false

    /// resumes the OnUpdate systems
    let unpause () = updating <- true

    /// checks whether the loop still runs
    let isRunning () = running

    /// starts running the assigned systems for each phase
    let progress () =
        for (types,fn) in on_load do fn (Queries.get types)
        for (types,fn) in post_load do fn (Queries.get types)  
        while running do
            if updating then
                for (types,fn) in pre_update do fn (Queries.get types)  
                for (types,fn) in on_update do fn (Queries.get types)  
                for (types,fn) in post_update do fn (Queries.get types)  
            for (types,fn) in pre_render do fn (Queries.get types)  
            for (types,fn) in on_render do fn (Queries.get types)  
            for (types,fn) in post_render do fn (Queries.get types)  
            for (types,fn) in on_validate do fn (Queries.get types)  
        for (types,fn) in pre_store do fn (Queries.get types)  
        for (types,fn) in on_store do fn (Queries.get types)  
        for (types,fn) in on_exit do fn (Queries.get types)
    

    /// starts running the assigned systems for each phase for a predifined number of iterations
    let progress_N (n_iterations:option<int>) count =
        let sw = if count then System.Diagnostics.Stopwatch() else null
        let mutable i = match n_iterations with | Some n -> n | None -> 0
        for (types,fn) in on_load do fn (Queries.get types)
        for (types,fn) in post_load do fn (Queries.get types)  
        let struct(x,y) = Console.GetCursorPosition()
        while running do
            if count then
                sw.Reset()
                sw.Start()
            if updating then
                for (types,fn) in pre_update do fn (Queries.get types)  
                for (types,fn) in on_update do fn (Queries.get types)  
                for (types,fn) in post_update do fn (Queries.get types)  
            for (types,fn) in pre_render do fn (Queries.get types)  
            for (types,fn) in on_render do fn (Queries.get types)  
            for (types,fn) in post_render do fn (Queries.get types)  
            for (types,fn) in on_validate do fn (Queries.get types)  
            if count then
                sw.Stop()
            // for debugging and testing keep it like that to prevent eternal loop
            // keep it a single loop
            if i <= 0 then quit ()
            i <- i - 1
            if count then
                Console.SetCursorPosition(x,y)
                printfn "iteration: %d dt: %A" i (sw.Elapsed)
                Console.SetCursorPosition(x,y)
        for (types,fn) in pre_store do fn (Queries.get types)  
        for (types,fn) in on_store do fn (Queries.get types)  
        for (types,fn) in on_exit do fn (Queries.get types)


/// Observers are similar to systems, in that they are queries that are combined with a callback. 
/// The difference between systems and observers is that systems are executed periodically for all matching entities, 
/// whereas observers are executed whenever a matching event occurs.
module Observers = 
    let on_add     = ResizeArray<Observer>()
    let on_set     = ResizeArray<Observer>()
    let on_update  = ResizeArray<Observer>()
    let on_remove  = ResizeArray<Observer>()
    let on_sort    = ResizeArray<Observer>()
    let on_iterate = ResizeArray<Observer>()
    
    /// The observers are created post-load
    let create (trigger:Trigger) (types:Types) (fn:Entities -> unit) =
        Systems.add PostLoad types (fun _ -> 
            // Queries.build types
            match trigger with
            | OnAdd -> on_add.Add (types,fn)
            | OnSet -> on_set.Add (types,fn)
            | Trigger.OnUpdate -> on_update.Add (types,fn)
            | OnRemove -> on_remove.Add (types,fn)
            | OnSort -> on_sort.Add (types,fn)
            | OnIterate -> on_iterate.Add (types,fn)        
        )

    /// runs the obersers for the On Entity.add event
    let triggerOnAdd<'T> () =
        for (types,fn) in on_add do fn (Queries.get types)            

    /// runs the obersers for the On Entity.set event
    let triggerOnSet<'T> () =
        for (types,fn) in on_set do fn (Queries.get types)            

    /// runs the obersers for the On Entity.remove event
    let triggerOnRemove<'T> () =
        for (types,fn) in on_remove do fn (Queries.get types)            
        


module Entity =
    let private entities = System.Collections.Generic.Stack<Entity>()
    let private entity_names = System.Collections.Generic.Dictionary<Entity,string>()
    let private singletons = System.Collections.Generic.Dictionary<string,Entity>()
    let mutable private last: Entity = 0x00u
    // let mutable private last: Entity = 0x01u
    let mutable refs_table = new Dictionary<Type,System.Collections.IDictionary>()

    let private get_ref<'T> () =
        if not (refs_table.ContainsKey(typeof<'T>)) then
            let dict = Dictionary<Entity,'T>()
            refs_table.Add(typeof<'T>, dict :> System.Collections.IDictionary)
            dict
        else
            refs_table[typeof<'T>] :?> Dictionary<Entity,'T>

    /// OBSOLETE: was meant to add Reference types that are assosiated with entities
    /// better set these instances on entities with a regular |> set
    let addRef<'T> (t:'T) (id:Entity) =
        let dict = get_ref<'T>()
        match dict.TryAdd(id,t) with
        | true -> id
        | false -> failwith "refs_table failed to add id:Entity to refs table"

    /// OBSOLETE: was meant to fetch Reference types that are assosiated with entities
    /// better set these instances on entities with a regular |> set
    let getRef<'T> (id:Entity) =
        let dict = get_ref<'T>()
        dict[id]

    /// creates a new entity - id
    let create () =
        match entities.Count with
        | 0 -> 
            last <- last + 1u
            last
        | _ ->
            entities.Pop()

    /// resets id to 0
    /// Use very carefully. i.e. When destroying world
    let reset () = last <- 0u

    /// destroys an entity, and removes its components
    let destroy (id:Entity) =
        entities.Push id
        for components in Components.components_table.Values do
            components.Remove id
        if entity_names.ContainsKey id then ignore (entity_names.Remove(id))

    /// ckecks whether a id - uint value exists
    let exist (id:Entity) = 
        if id <= last && not (entities.Contains id) then true else false      

    /// adds some component over an entity 
    let add<'T> (id:Entity) =
        let components = Components.get<'T>()
        if not (components.Contains id) then
            components.Insert(id)
            Queries.add typeof<'T> id
            Observers.triggerOnAdd<'T>()
        id

    /// adds some component with a given value over an entity
    let set (value:'T) (id:Entity) =
        let components = Components.get<'T>()
        if not (components.Contains id) then 
            components.Add(id, value) 
            Queries.add typeof<'T> id
        else components[id] <- value
        Observers.triggerOnSet<'T>()
        id

    /// removes a component from an entity
    let remove<'T> (id:Entity) =
        let components = Components.get<'T>()
        if components.Contains id then
            components.Remove id
            Queries.remove typeof<'T> id
            Observers.triggerOnRemove<'T>()
        id

    /// returns the Value of the Component of type 'T for a specific entity id
    let get<'T> (id:Entity) =
        let components = Components.get<'T>()
        components[id]

    /// returns the Value of the Component of type 'T for a specific entity id
    let tryGet<'T> (id:Entity) =
        let components = Components.get<'T>()
        if components.Contains(id) then 
            ValueSome (components[id])
        else ValueNone

    /// ckecks if an entity id has some type of Component
    let has<'T> (id:Entity) =
        let components = Components.get<'T>()
        components.Contains(id)

    /// adds a tag to that entity
    let tag (str:string) (id:Entity) =
        match entity_names.ContainsKey id with
        | true -> entity_names[id] <- str
        | false -> entity_names.Add(id, str)
        id

    /// returns an entity from its tag
    let get_tagged (str:string) =
        let mutable r = 0u
        if entity_names.ContainsValue str then
            for kvp in entity_names do
                let t = kvp.Key
                let c = kvp.Value
                if c = str then r <- t
        if r = 0u then failwith $"{str} -tag is not present in Entities"
        r

    /// returns an entity from its name assigned as singleton
    let singleton str =
        let mutable e = 0u;
        match singletons.TryGetValue(str, &e) with
        | true -> e
        | false -> 
            e <- create()
            singletons.Add(str,e)
            e

    /// prints the component-types that are assigned over an entity
    /// mostly for debugging purposes
    let printComponents (id:Entity) =
        printf $"0x{id:X6} components: ["
        for kvp in Components.components_table do
            let t = kvp.Key
            let c = kvp.Value
            if c.Contains id then printf $"{t.Name}, "
        printfn "]"
        id

    /// returns a list of the component types assigned to entity
    let components (id:Entity) =
        let _comps = ResizeArray()
        for kvp in Components.components_table do
            let t = kvp.Key
            let c = kvp.Value
            if c.Contains id then _comps.Add(t)
        List.ofArray (_comps.ToArray())

    /// returns a formated string representation of the entity
    let sprintf (id:Entity) =
        if entity_names.ContainsKey id then entity_names[id] else $"0x{id:X6}"

    /// prints a formated string representation of the entity
    let printfn (id:Entity) =
        Console.WriteLine(sprintf id)
        // Console.WriteLine("0x{0:X6}", id)
        
    /// prints a formated string representation of the entity withount new line
    let printf (id:Entity) =
        Console.Write(sprintf id)
    //     Console.Write("0x{0:X6}, ", id)

    // /// gets an entity assigned as singleton
    // let fetch str = singletons[str]

        
// uses these as keywords for better scripting ergonomy of the API        
[<AutoOpen>]
module FnDecls =
    let entity = Entity.create
    let singleton = Entity.singleton
    let add<'T> = Entity.add<'T>
    let set<'T> (v:'T) e = Entity.set v e
    let get<'T> = Entity.get<'T>
    let has<'T> = Entity.has<'T>
    let tryGet<'T> = Entity.tryGet<'T>
    let entity_tagged (str:string) = Entity.create () |> Entity.tag str
    let system = Systems.add
    let observer = Observers.create
    let query = Queries.get
    let relate = Relation.create
    let task_new (fn:unit -> unit) = Task.Factory.StartNew(fn)
    let wait_all (tasks:Task[]) = Task.WaitAll(tasks)
    
    let inline parallel_for (num_threads:int) (ids:Entities) ([<InlineIfLambda>] fn: Entity -> unit) =
        let options = Tasks.ParallelOptions(MaxDegreeOfParallelism = num_threads)
        Tasks.Parallel.For(0, ids.Count, options, (fun i -> fn ids[i]))
        |> ignore

    let prefab1  (a:'T) e = e |> set a
    let prefab2 (a:'T) (b:'U) e = e |> set a |> set b
    let prefab3 (a:'T) (b:'U) (c:'K) e = e |> set a |> set b |> set c
    let prefab4 (a:'T) (b:'U) (c:'K) (d:'V) e = e |> set a |> set b |> set c |> set d
        

        
// /// a pipeline schedules and runs systems
// module Pipeline =
//     let systems = []
    
// /// Events manager
// /// an event determines when an observer is invoked
// module Events =
//     let mutable events_queue = new Queue<obj>()
