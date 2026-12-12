namespace SE.Spatial

open SE
open SE.Core
open System
open System.Numerics
open System.Collections
open FSharp.Core

module Quadtree =
    
    // type [<Struct>] NodeKind = | Internal | Boundary | External

    type Node<'T> =
        | Node of parent:Node<'T> * children:Node<'T>[] * idx:int * level:int * v_min:Vector2 * v_max:Vector2
        | Leaf of parent:Node<'T> * value:ref<ValueOption<'T>> * idx:int * level:int * v_min:Vector2 * v_max:Vector2 
        | Empty

    let rec write_vertices (node:Node<'T>) (fs:System.IO.StreamWriter) =
        match node with
        | Node (_,c,_,_,_,_) ->
            for ci in c do write_vertices ci fs

        | Leaf (_,v,_,_,v_min,v_max) ->
            let p = v_min + (v_max - v_min) / 2f
            fs.WriteLine($"{p.X}  {p.Y}")
            
        | Empty -> ()
        
    let rec vertices_to_points (node:Node<'T>) (points:ResizeArray<Vector2>) =
        match node with
        | Node (_,c,_,_,_,_) ->
            for ci in c do vertices_to_points ci points

        | Leaf (_,v,_,_,v_min,v_max) ->
            let p = v_min + (v_max - v_min) / 2f
            points.Add(p)
            
        | Empty -> ()
        
    let rec vertices_to_polygons (node:Node<'T>) (fill: 'T -> float32) (points:ResizeArray<Vector3>) =
        match node with
        | Node (_,c,_,_,_,_) ->
            for ci in c do vertices_to_polygons ci fill points

        | Leaf (_,v,_,_,v_min,v_max) ->
            let d = fill v.Value.Value
            let v0 = Vector3(v_min.X, v_min.Y, d)
            let v1 = Vector3(v_min.X, v_max.Y, d)
            let v2 = Vector3(v_max.X, v_max.Y, d)
            let v3 = Vector3(v_max.X, v_min.Y, d)
            points.Add(v0)
            points.Add(v1)
            points.Add(v2)
            points.Add(v3)
            
        | Empty -> ()
        
    let rec values_from_vertices (node:Node<'T>) (points:ResizeArray<'T>) =
        match node with
        | Node (_,c,_,_,_,_) ->
            for ci in c do values_from_vertices ci points

        | Leaf (_,v,_,_,v_min,v_max) ->
            match v.Value with
            | ValueSome V -> points.Add(V)
            | ValueNone -> ()
            
        | Empty -> ()
        
    let rec write_rects (node:Node<'T>) (fs:System.IO.StreamWriter) =
        match node with
        | Node (_,c,_,_,_,_) ->
            for ci in c do write_rects ci fs

        | Leaf (_,v,_,_,v_min,v_max) ->
            let v1 = v_min
            let v2 = Vector2(v_min.X, v_max.Y)
            let v3 = v_max
            let v4 = Vector2(v_max.X, v_min.Y)
            fs.WriteLine($"{v1.X}  {v1.Y}")
            fs.WriteLine($"{v2.X}  {v2.Y}")
            
            fs.WriteLine($"{v2.X}  {v2.Y}")
            fs.WriteLine($"{v3.X}  {v3.Y}")
            
            fs.WriteLine($"{v3.X}  {v3.Y}")
            fs.WriteLine($"{v4.X}  {v4.Y}")

            fs.WriteLine($"{v4.X}  {v4.Y}")
            fs.WriteLine($"{v1.X}  {v1.Y}")
            fs.WriteLine("\n")
            
        | Empty -> ()
    
    let rec write_rects_to_sb (node:Node<'T>) (sb:System.Text.StringBuilder) =
        match node with
        | Node (_,c,_,_,_,_) ->
            for ci in c do write_rects_to_sb ci sb

        | Leaf (_,v,_,_,v_min,v_max) ->
            let v1 = v_min
            let v2 = Vector2(v_min.X, v_max.Y)
            let v3 = v_max
            let v4 = Vector2(v_max.X, v_min.Y)
            sb.AppendLine($"{v1.X}  {v1.Y}") |> ignore
            sb.AppendLine($"{v2.X}  {v2.Y}") |> ignore
            
            sb.AppendLine($"{v2.X}  {v2.Y}") |> ignore
            sb.AppendLine($"{v3.X}  {v3.Y}") |> ignore
            
            sb.AppendLine($"{v3.X}  {v3.Y}") |> ignore
            sb.AppendLine($"{v4.X}  {v4.Y}") |> ignore

            sb.AppendLine($"{v4.X}  {v4.Y}") |> ignore
            sb.AppendLine($"{v1.X}  {v1.Y}") |> ignore
            sb.AppendLine("\n") |> ignore 
            
        | Empty -> ()
    
    let create<'T> N (v_min:Vector2) (v_max:Vector2) =
        let n = log10 (double N) / log10 2. |> ceil |> int
        let j = 0
        let node = Node (Empty, Array.create<Node<'T>> 4 Empty, 0, 0, v_min, v_max)
        node
        
    let parent = function | Node (p,_,_,_,_,_) | Leaf (p,_,_,_,_,_) -> p | Empty -> failwith "attempted to get parent on Empty Node"
    
    let children = function | Node (_,c,_,_,_,_) -> c | _ -> failwith "node has no children"

    let center = function | Leaf (_,_,_,_,v_min,v_max) | Node (_,_,_,_,v_min,v_max) -> v_min + (v_max - v_min) / 2.f | Empty -> failwith "attempty to get center of Empty node"

    let (==) a b = FSharp.Core.LanguagePrimitives.PhysicalEquality a b

    let intersect (p:Vector2) (v_min:Vector2) (v_max:Vector2) =
        let x = v_min.X <= p.X && p.X <= v_max.X
        let y = v_min.Y <= p.Y && p.Y <= v_max.Y
        x && y

    let rec count_rec (j:byref<int>) = function
        | Node (_,children,_,_,_,_) ->
             for c in children do count_rec &j c
        | Leaf _ -> j <- j + 1
        | Empty -> ()

    let rec count_total_rec (j:byref<int>) (node:Node<'T>) =
        j <- j + 1
        match node with 
        | Node (_,children,_,_,_,_) ->
            for c in children do count_total_rec &j c
        | _ -> ()

    let rec copy (source:Node<'T>) (dest:Node<'T>) =
        match (source,dest) with
        | Node (_,c,i,l,v_min,v_max), Node (_,_,_,l',_,_) when l = l' ->
            for i in 0..c.Length-1 do 
                copy c[i] dest

        | Node (_,c,i,l,v_min,v_max), Node (_,c',_,l',_,_) when l' < l ->
            let dest' = Node (dest,(Array.create<Node<'T>> 4 Empty),i,l,v_min,v_max)
            c'[i] <- dest'
            
            for i in 0..c.Length-1 do 
                copy c[i] dest'

        | Leaf (_,v,i,l,v_min,v_max), Node (_,c',_,_,_,_) ->
            c'[i] <- Leaf (dest,(ref v.Value),i,l,v_min,v_max)

        | Empty, _ -> ()

        | _, _ -> failwith "Not Implemented case"


    let rec copy_value (source:Node<'T>) (dest:Node<'T>) =
        match (source,dest) with
        | Node (_,c,i,l,_,_), Node (_,c',i',l',_,_) when l = l' && i = i' ->
            for j in 0..c.Length-1 do 
                copy c[j] c'[j]

        | Leaf (_,v,_,_,_,_), Leaf (_,v',_,_,_,_) ->
            v'.Value <- v.Value

        | Empty, Empty -> ()

        | _, _ -> failwith "Not Implemented case"


    // let is_quadant = function
        // | Node (p,c,_,_,_,_) -> Array.forall (function Leaf _ -> true | _ -> false) c 
        // | _ -> false

    let (|FilledBranch|LowestBranch|MidBranch|) node =
        match node with
        | Node _ -> MidBranch 
        | Leaf (p,_,_,_,_,_) when Array.forall (function Leaf _ -> true | _ -> false) (children p) -> FilledBranch
        | Leaf (p,_,_,_,_,_) when Array.forall (function Node _ -> false | _ -> true) (children p) -> LowestBranch
        | _ -> MidBranch

    // /// convert a Node to Leaf
    // let rec trim n k v (node:Node<'T>) =
    //     match node with 
    //     | Leaf (p,_,_,l,_,_) when n = l ->
    //         if (Array.forall (function Node _ -> false | _ -> true) (children p)) then 
    //             match p with
    //             | Node (P,C,I,L,V1,V2) ->
    //                 let mutable value: ValueOption<'T> = v
    //                 for ci in C do
    //                     match ci with
    //                     | Leaf (_,V,_,_,_,_) when V.Value.IsSome -> value <- ValueSome V.Value.Value
    //                     | _ -> ()
                        
    //                 (children P)[I] <- Leaf (P,ref value,I,L,V1,V2)
    //                 (children P)[I]
    //             | _ -> node
    //         else
    //             node

    //     | Leaf (p,_,_,l,_,_) when n - l < k ->
    //         if (Array.forall (function Leaf _ -> true | _ -> false) (children p)) then 
    //             match p with
    //             | Node (P,C,I,L,V1,V2) ->
    //                 let mutable value: ValueOption<'T> = v
    //                 for ci in C do
    //                     match ci with
    //                     | Leaf (_,V,_,_,_,_) when V.Value.IsSome -> value <- ValueSome V.Value.Value
    //                     | _ -> ()
                        
    //                 (children P)[I] <- Leaf (P,ref value,I,L,V1,V2)
    //                 (children P)[I]
    //             | _ -> node
    //         else
    //             node
    //     | Empty ->
    //         failwith "tried to trim Empty Node"
    //     | _ -> node
    
    /// convert a Node to Leaf
    let rec trim n k v (node:Node<'T>) =
        match node with 
        | Leaf (Node(p,c,i,ll,v1,v2),_,_,l,_,_) & LowestBranch when n = l ->
            let mutable value: ValueOption<'T> = v
            for ci in c do
                match ci with
                | Leaf (_,v,_,_,_,_) when v.Value.IsSome -> value <- ValueSome v.Value.Value
                | _ -> ()
                
            (children p)[i] <- Leaf (p,ref value,i,ll,v1,v2)
            (children p)[i]

        | Leaf (Node(p,c,i,ll,v1,v2),_,_,l,_,_) & FilledBranch when n - l < k ->
            let mutable value: ValueOption<'T> = v
            for ci in c do
                match ci with
                | Leaf (_,v,_,_,_,_) when v.Value.IsSome -> value <- ValueSome v.Value.Value
                | _ -> ()
                
            (children p)[i] <- Leaf (p,ref value,i,ll,v1,v2)
            (children p)[i]
            
        | Empty -> failwith "tried to trim Empty Node"
        | _ -> node

    /// convert a Leaf to Node
    let rec dense n (node:Node<'T>) =
        match node with
        | Leaf (p,v,i,l,v1,v2) when l < n ->
            let _children = Array.create<Node<'T>> 4 Empty
            let _this = Node (p, _children, i, l, v1, v2)
            let _value = v.Value
            (children p)[i] <- _this            

            let o = v1 + (v2 - v1) / 2f
            do
                let v_min = Vector2(v1.X, o.Y)            
                let v_max = Vector2(o.X, v2.Y) 
                _children[0] <- Leaf (_this, ref _value, 0, (l+1), v_min, v_max)
            do
                let v_min = Vector2(o.X, o.Y)            
                let v_max = Vector2(v2.X, v2.Y) 
                _children[1] <- Leaf (_this, ref _value, 1, (l+1), v_min, v_max)
            do
                let v_min = Vector2(v1.X, v1.Y)            
                let v_max = Vector2(o.X, o.Y) 
                _children[2] <- Leaf (_this, ref _value, 2, (l+1), v_min, v_max)
            do
                let v_min = Vector2(o.X, v1.Y)            
                let v_max = Vector2(v2.X, o.Y) 
                _children[3] <- Leaf (_this, ref _value, 3, (l+1), v_min, v_max)

            _this

        | Node (_,c,_,_,_,_) ->
            for ci in c do dense n ci |> ignore
            c[0]

        | _ -> node


    let rec traverse (p:Vector2) n k (node:Node<'T>) =
        match node with
        | Empty -> failwith "traversed to empty node, make sure that root is not out of bounds"

        | Leaf (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            traverse p n k parent
            |> trim n k ValueNone
            
        | Leaf _ ->
            node
            |> trim n k ValueNone

        | Node (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            traverse p n k parent
            |> trim n k ValueNone

        | Node (_,c,_,l,v1,v2) ->   // traverse forward 
            let mutable v_min = v1
            let mutable v_max = v2
            let mutable idx = 0

            let o = v_min + (v_max - v_min) / 2f
            idx <- idx + if p.X < o.X then 0 else 1
            idx <- idx + if p.Y > o.Y then 0 else 2

            match idx with
            | 0 ->
                v_min <- Vector2(v_min.X, o.Y)            
                v_max <- Vector2(o.X, v_max.Y) 
            | 1 -> 
                v_min <- Vector2(o.X, o.Y)            
                v_max <- Vector2(v_max.X, v_max.Y) 
            | 2 -> 
                v_min <- Vector2(v_min.X, v_min.Y)            
                v_max <- Vector2(o.X, o.Y) 
            | 3 -> 
                v_min <- Vector2(o.X, v_min.Y)            
                v_max <- Vector2(v_max.X, o.Y) 
            | _ ->
                failwith "improper idx value"

            match c[idx] with
            | Empty when l >= n ->
                c[idx] <- Leaf (node, ref ValueNone, idx, n, v_min, v_max)
                traverse p n k c[idx]
                |> trim n k ValueNone

            | Empty ->
                c[idx] <- Node (node, Array.create<Node<'T>> 4 Empty, idx, (l+1), v_min, v_max) 
                traverse p n k c[idx]
                |> trim n k ValueNone
                
            | _ ->
                traverse p n k c[idx]
                |> trim n k ValueNone


    /// inserts a node to a tree without trimming
    let rec insert (p:Vector2) n (node:Node<'T>) =
        match node with
        | Empty -> failwith "traversed to empty node, make sure that root is not out of bounds"

        | Leaf (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            insert p n parent
            
        | Leaf _ ->
            node

        | Node (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            insert p n parent

        | Node (_,c,_,l,v1,v2) ->   // traverse forward 
            let mutable v_min = v1
            let mutable v_max = v2
            let mutable idx = 0

            let o = v_min + (v_max - v_min) / 2f
            idx <- idx + if p.X < o.X then 0 else 1
            idx <- idx + if p.Y > o.Y then 0 else 2

            match idx with
            | 0 ->
                v_min <- Vector2(v_min.X, o.Y)            
                v_max <- Vector2(o.X, v_max.Y) 
            | 1 -> 
                v_min <- Vector2(o.X, o.Y)            
                v_max <- Vector2(v_max.X, v_max.Y) 
            | 2 -> 
                v_min <- Vector2(v_min.X, v_min.Y)            
                v_max <- Vector2(o.X, o.Y) 
            | 3 -> 
                v_min <- Vector2(o.X, v_min.Y)            
                v_max <- Vector2(v_max.X, o.Y) 
            | _ ->
                failwith "improper idx value"

            match c[idx] with
            | Empty when l >= n ->
                c[idx] <- Leaf (node, ref ValueNone, idx, n, v_min, v_max)
                insert p n c[idx]

            | Empty ->
                c[idx] <- Node (node, Array.create<Node<'T>> 4 Empty, idx, (l+1), v_min, v_max) 
                insert p n c[idx]
                
            | _ ->
                insert p n c[idx]

        
    let rec traverse_retain (p:Vector2) (node:Node<'T>) =
        match node with
        | Empty -> node

        | Leaf (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            traverse_retain p parent
            
        | Leaf _ -> node

        | Node (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            traverse_retain p parent

        | Node (_,c,_,l,v_min,v_max) ->   // traverse forward 
            let mutable idx = 0
            let o = v_min + (v_max - v_min) / 2f
            idx <- idx + if p.X < o.X then 0 else 1
            idx <- idx + if p.Y > o.Y then 0 else 2

            if idx < 0 || idx > 3 then failwith "improper idx value"

            match c[idx] with
            | Empty -> c[idx]                
            | _ -> traverse_retain p c[idx]              
               
        

    let rec remove (p:Vector2) n (node:Node<'T>) =
        match node with
        | Empty -> false

        | Leaf (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            remove p n parent
            
        | Leaf (parent,_,i,_,_,_) ->
            let c = children parent
            let mutable b' = false
            let mutable j = 0
            while not b' && j < c.Length do
                b' <- if i = j || c[j].IsEmpty then false else true       
                j <- j + 1

            match b' with
            | true -> 
                c[i] <- Empty
                true
            | false ->
                c[i] <- Empty
                remove p n parent
            
        | Node (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            remove p n parent

        | Node (_,c,_,l,v1,v2) ->   // traverse forward 
            let mutable v_min = v1
            let mutable v_max = v2
            let mutable idx = 0

            let o = v_min + (v_max - v_min) / 2f
            idx <- idx + if p.X < o.X then 0 else 1
            idx <- idx + if p.Y > o.Y then 0 else 2

            match idx with
            | 0 ->
                v_min <- Vector2(v_min.X, o.Y)            
                v_max <- Vector2(o.X, v_max.Y) 
            | 1 -> 
                v_min <- Vector2(o.X, o.Y)            
                v_max <- Vector2(v_max.X, v_max.Y) 
            | 2 -> 
                v_min <- Vector2(v_min.X, v_min.Y)            
                v_max <- Vector2(o.X, o.Y) 
            | 3 -> 
                v_min <- Vector2(o.X, v_min.Y)            
                v_max <- Vector2(v_max.X, o.Y) 
            | _ ->
                failwith "improper idx value"

            remove p n c[idx]

    /// return the node closest to the point
    /// NOT nessesary a leaf node, just the furthest lavel that intersects x,y from the root
    let rec traverse_map (p:Vector2) (node:Node<'T>) =
        match node with
        | Empty -> failwith "MUST not traverse to EMPTY"

        | Leaf (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            traverse_map p parent
            
        | Leaf _ -> node

        | Node (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            traverse_map p parent

        | Node (_,c,_,l,v_min,v_max) ->   // traverse forward 
            let mutable idx = 0
            let o = v_min + (v_max - v_min) / 2f
            idx <- idx + if p.X < o.X then 0 else 1
            idx <- idx + if p.Y > o.Y then 0 else 2

            if idx < 0 || idx > 3 then failwith "improper idx value"

            // fix this part to return closest leaf node and not just the nodes
            match c[idx] with
            | Empty ->
                // c[idx]
                let mutable j' = -1
                let mutable d' = (p - center node).Length()
                
                for j in 0..3 do
                    match c[j] with
                    | Node _ | Leaf _ when j <> idx ->
                        let x' = (p - center c[j]).Length()
                        if d' > x' then
                            d' <- x'
                            j' <- j
                    | _ -> ()                        

                if j' > -1 then c[j'] else c[idx]
                    
            | _ -> traverse_map p c[idx]              


    let rec traverse_closest (p:Vector2) (node:Node<'T>) =
        match node with
        | Empty -> failwith "MUST not traverse to EMPTY"

        // | Leaf (parent,_,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            // node
        
        | Leaf _ -> node
        
        | Node (parent,c,_,l,v_min,v_max) when not (intersect p v_min v_max) ->
            let mutable j' = -1
            let mutable d' = (p - center node).Length()
            
            for j in 0..3 do
                match c[j] with
                | Node _ | Leaf _  ->
                    let x' = (p - center c[j]).Length()
                    if d' > x' then
                        d' <- x'
                        j' <- j
                | _ -> ()                        

            if j' > -1 then
                traverse_closest p c[j']
            else
                let mutable jj = 0
                let mutable dd = Single.MaxValue
                
                for j in 0..3 do
                    match c[j] with
                    | Leaf _  ->
                        let x' = (p - center c[j]).Length()
                        if dd > x' then
                            dd <- x'
                            jj <- j
                    | _ -> ()
                c[jj]                  
                

        | Node (_,c,_,l,v_min,v_max) ->   // traverse forward 
            let mutable idx = 0
            let o = v_min + (v_max - v_min) / 2f
            idx <- idx + if p.X < o.X then 0 else 1
            idx <- idx + if p.Y > o.Y then 0 else 2

            if idx < 0 || idx > 3 then failwith "improper idx value"

            match c[idx] with
            | Empty ->
                let mutable j' = -1
                let mutable d' = (p - center node).Length()
            
                for j in 0..3 do
                    match c[j] with
                    | Node _ | Leaf _  ->
                        let x' = (p - center c[j]).Length()
                        if d' > x' then
                            d' <- x'
                            j' <- j
                    | _ -> ()                        

                if j' > -1 then
                    traverse_closest p c[j']
                else
                    let mutable jj = 0
                    let mutable dd = Single.MaxValue
                
                    for j in 0..3 do
                        match c[j] with
                        | Leaf _  ->
                            let x' = (p - center c[j]).Length()
                            if dd > x' then
                                dd <- x'
                                jj <- j
                        | _ -> ()
                    c[jj]                  
                  
            | _ -> traverse_closest p c[idx]              
            

    // let contains i j idx =        
    //     0 <= i + j + idx && i + j + idx <= 3

    
    /// dx and dy are the minumum dv elements of the tree
    let iterate_node i j (node:Node<'T>) =
        match node with
        | _ when i = 0 && j = 0 -> node

        | Leaf (_,_,_,_,v_min,v_max) | Node (_,_,_,_,v_min,v_max) ->
            let c = v_min + (v_max - v_min) / 2.f
            let dx = (v_max - v_min).X / 2.f
            let dy = (v_max - v_min).Y / 2.f
            let dx' = float32(sign i) * (dx * 1.125f)
            let dy' = float32(sign j) * (dy * 1.125f)
            let dv = Vector2(dx', dy')
            
            let mutable v = c + dv

            let mutable I = abs i
            let mutable J = abs j

            // this will work only for on cell displacement
            while intersect v v_min v_max  && (I > 0 || J > 0) do
                v <- v + dv   // displace the point until it does not intersect the cell

                if not (intersect v v_min v_max) then
                    I <- I - 1
                    J <- J - 1

            traverse_retain v node 
            
        | Empty -> failwith "run iterate on EMPTY node, failed"


    /// dx and dy are the minumum dv elements of the tree
    let iterate i j dx dy (node:Node<'T>) =
        match node with
        | _ when i = 0 && j = 0 -> node
        
        // | Empty -> failwith "cannot iterate on Empty node"
        // | Empty -> node

        | Leaf (_,_,_,_,v_min,v_max) | Node (_,_,_,_,v_min,v_max) ->
            let c = v_min + (v_max - v_min) / 2.f
            let dx' = float32(sign i) * dx
            let dy' = float32(sign j) * dy
            let dv = Vector2(dx', dy')
            
            let mutable v = c
            // let mutable n = node
            // let mutable tmp = node

            let mutable I = abs i
            let mutable J = abs j

            // this will work only for on cell displacement
            while intersect v v_min v_max  && (I > 0 || J > 0) do
                v <- v + dv   // displace the point until it does not intersect the cell

                if not (intersect v v_min v_max) then
                    I <- I - 1
                    J <- J - 1

            traverse_retain v node 
            
        | Empty -> failwith "run iterate on EMPTY node, failed"

            // while n == tmp && (I > 0 || J > 0) do
            //     v <- v + dv
            //     n <- traverse_retain v n          
                
            //     if not (tmp == n) then
            //         tmp <- n
            //         I <- I - 1
            //         J <- J - 1                    
            // n
        
    // let try_iterate i j (node:Node<'T>) =
    //     match node with
    //     | _ when i = 0 && j = 0 -> node
        
    //     | Leaf (_,_,_,l,v_min,v_max) | Node (_,_,_,l,v_min,v_max) ->
    //         let dv = v_max - v_min
    //         let dx = dv.X / 2.f + 1e-5f
    //         let dy = dv.Y / 2.f + 1e-5f
    //         let c = v_min + (v_max - v_min) / 2.f
    //         let dr = Vector2(float32 i * dx, float32 j * dy)
            
    //         let mutable _v = c
    //         let mutable _n = node
    //         let mutable tmp = node

    //         let mutable I = abs i
    //         let mutable J = abs j
    //         while _n == tmp && (I > 0 || J > 0) do
    //             _v <- _v + dr
    //             _n <- traverse_retain _v _n           
                    
    //             if not (tmp == _n) then
    //                 tmp <- _n
    //                 I <- I - 1
    //                 J <- J - 1                    
    //         _n

    //     | Empty -> node
        

    let rec iterate_sum (add:'T -> 'T -> 'T) (_n:byref<int>) (acc:byref<'T>) (node:Node<'T>) = 
    // let rec iterate_sum (_n:byref<int>) (acc:byref<'T>) (node:Node<'T>) = 
        match node with
        | Leaf (_,v,_,_,_,_) ->
            _n <- _n + 1
            acc <- add acc v.Value.Value
            // acc <- Operators.(+) acc (v.Value.Value)
            
        | Node (_,c,_,_,_,_) ->
            for ci in c do iterate_sum add &_n &acc ci

        | Empty -> ()


    // let kindof dx dy (u:Node<'T>) =
    // // let (|Internal|Boundary|External|) dx dy u =
    //     let b = iterate -1 0 dx dy u
    //     let d = iterate 0 -1 dx dy u
    //     let e = iterate 0 0 dx dy u
    //     let f = iterate 0 1 dx dy u
    //     let h = iterate 1 0 dx dy u

    //     match (b,d,e,f,h) with
    //     | _,_,Empty,_,_ -> External
    //     | Leaf _, Leaf _, Leaf _, Leaf _, Leaf _ -> Internal
    //     | _,_,_,_,_ -> Boundary
   
    // let kindof (u:Node<'T>) =
    let (|Internal|External|Boundary|) (u:Node<'T>) =
        let b = iterate_node -1 0 u
        let d = iterate_node 0 -1 u
        // let e = iterate 0 0 dx dy u
        let f = iterate_node 0 1 u
        let h = iterate_node 1 0 u

        match (b,d,u,f,h) with
        | _,_,Empty,_,_ -> External
        | Leaf _, Leaf _, Leaf _, Leaf _, Leaf _ -> Internal
        | _,_,_,_,_ -> Boundary
     

    let contains (p:Vector2) (node:Node<'T>) =
        match (traverse_retain p node) with
        | Leaf _ -> true
        | Empty -> false
        | Node _ -> failwith "contains SHOULD traverse to deepest level"


    let valueof = function
        | Leaf (_,v,_,_,_,_) -> v.Value.Value
        | _ -> failwith "The tmp_node HAS to be a Leaf, with an ASSIGNED value!!"


    /// iterate all the leaf nodes of the tree
    /// The equivalent of a for-loop for the quadtree
    let rec iter (fn:Node<'T> -> unit) (node:Node<'T>) =
        match node with
        | Node (_,c,_,_,_,_) -> for ci in c do iter fn ci            
        | Leaf _ -> fn node
        | Empty -> ()


    /// traverses the whole tree and trims / denses the quadants
    let rec update n k (node:Node<'T>) (_trim:Node<'T> -> bool) (_dense:Node<'T> -> bool) (_set:Node<'T> -> 'T) =
        match node with
        | Leaf (p,c,i,_,_,_) & FilledBranch ->
            if _trim node then
                trim n k (ValueSome(_set node)) node |> ignore

            elif _dense node then
                dense n node |> ignore

        | Node (_,c,_,_,_,_) ->
            for ci in c do update n k ci _trim _dense _set

        | _ -> ()


    let rec morph (source:Node<'T>) (dest:Node<'T>) add div =
    // let rec morph (source:Node<'T>) (dest:Node<'T>) (add:'T -> 'T -> 'T) (div: 'T -> double -> 'T) =
        match (source,dest) with
        | Node (_,c,i,l,_,_), Node (_,c',i',l',_,_) when i = i' && l = l' ->
            for j in 0..c.Length-1 do morph c[j] c'[j] add div

        | Node (_,c,i,l,_,_), Node (_,c',i',l',_,_) ->
            // for j in 0..c'.Length-1 do morph c[j] c'[j] add div   //  keep the source constant and traverse-forward the dest
            for j in 0..c'.Length-1 do morph source c'[j] add div   //  keep the source constant and traverse-forward the dest
            // failwith "The case Node, Node of different i,l should not happen (?)"
        
        // | Leaf (_,v,i,l,_,_), Leaf (_,v',i',l',_,_) when i = i' && l = l' ->
        | Leaf (_,v,i,l,_,_), Leaf (_,v',i',l',_,_) ->
            v'.Value <- ValueSome v.Value.Value

        | Node (_,c,i,l,_,_), Leaf (_,v,_,_,_,_) ->
            let mutable _n = 0
            let mutable _t = Operators.Unchecked.defaultof<'T> 

            iterate_sum add &_n &_t source
            v.Value <- ValueSome (div _t (double _n)) 

        | Leaf (_,v,_,_,_,_), Node (_,c,_,_,_,_) ->
            for ci in c do morph dest ci add div

        | Empty, _ -> ()

        | _, Empty -> ()


    let private task_new (fn:unit -> unit) = System.Threading.Tasks.Task.Factory.StartNew(fn)


    type Node<'T> with
        /// indexer on Node<'T> returns the local neighbours of the node
        member this.Item
            with get (i:int, j:int) = iterate_node i j this

    type Root<'T>(N:int, k:int, v_min:Vector2, v_max:Vector2) =
        let root = create<'T> N v_min v_max
        let n = log10 (float N) / log10 2. |> ceil |> int 
        let mutable cached_node = root
        // let mutable tmp_node = root
        let mutable stencil: BitArray = null
        let mutable add: ('T -> 'T -> 'T) = (fun a _ -> a)
        let mutable div: ('T -> double -> 'T) = (fun a _ -> a)

        let rec dd v _n = if _n < n then dd (v/2.f) (_n + 1) else v

        member this.GetCount() =
            let mutable c = 0
            count_rec &c root
            c

        member this.GetTotalCount() =
            let mutable c = 0
            count_total_rec &c root
            c

        member this.GetInternalCount() =
            let mutable c = 0
            let is_internal = function | Internal -> c <- c + 1 | _ -> ()
            iter is_internal root
            c

        member this.GetBoundaryCount() =
            let mutable c = 0
            let is_boundary = function | Boundary -> c <- c + 1 | _ -> ()
            iter is_boundary root
            c
        member this.MaxLevel = n

        member this.Rank = N

        member this.TrimLevel = k

        member this.Vmin = v_min
        member this.Vmax = v_max
        member this.Root = root

        member this.Copy() =
            let copy' = Root<'T>(N,k,v_min,v_max)
            copy root (copy'.Root) |> ignore            
            if this.Stencil <> null then
                copy'.Stencil <- BitArray(stencil)
            copy'                        

        member this.WritePoints(path:string) =
            use fs = System.IO.File.CreateText(path)
            write_vertices root fs
            fs.Close()

        member this.WriteRects(path:string) =
            use fs = System.IO.File.CreateText(path)
            write_rects root fs
            fs.Close()

        /// returns the Elements (their centers) of the quadtree as a list of points
        member this.AsPoints () =
            let points = ResizeArray<Vector2>(1000)
            vertices_to_points root points
            points.ToArray()

        member this.AsPolygons (fill: 'T -> float32) =
            let points = ResizeArray<Vector3>(1000)
            vertices_to_polygons root fill points
            points.ToArray()

        /// returns an array of all the elements values
        member this.GetValues () =
            let values = ResizeArray<'T>(1000)
            values_from_vertices root values
            values.ToArray()

        member this.CurrentNode with get() = cached_node and set value = cached_node <- value
        member this.dX = match root with | Node (_,_,_,_,v_min,v_max) -> dd (v_max.X - v_min.X) 0 | _ -> failwith "Root MUST be Node"    
        member this.dY = match root with | Node (_,_,_,_,v_min,v_max) -> dd (v_max.Y - v_min.Y) 0 | _ -> failwith "Root MUST be Node"    
        member this.Stencil with get() = stencil and set(value) = stencil <- value

        member this.Add with set value = add <- value
        member this.Div with set value = div <- value

        // member internal this.Tmp_node with get() = tmp_node and set value = tmp_node <- value
        member internal this.Cached_node with get() = cached_node and set value = cached_node <- value


        member this.Put(x:double, y:double, value:voption<'T>) =
            let p = Vector2(float32 x, float32 y)
            cached_node <- traverse p n k cached_node
            match cached_node with
            | Leaf (_,v,_,_,_,_) -> v.Value <- value
            | _ -> failwith "Item.get failed"         

        member this.Put(p:Vector2, value:voption<'T>) =
            cached_node <- traverse p n k cached_node
            match cached_node with
            | Leaf (_,v,_,_,_,_) -> v.Value <- value
            | _ -> failwith "Item.get failed"         


        member this.Remove(x:double, y:double) =
            let p = Vector2(float32 x, float32 y)
            cached_node <- if (remove p n cached_node) then root else cached_node
            
        member this.Remove(p:Vector2) =
            cached_node <- if (remove p n cached_node) then root else cached_node
            
            
        member this.Insert(x:double, y:double) =
            let p = Vector2(float32 x, float32 y)
            cached_node <- insert p n cached_node
            match cached_node with
            | Leaf (_,v,_,_,_,_) -> v.Value <- ValueNone
            | _ -> failwith "Item.get failed"         

        member this.Insert(p:Vector2) =
            cached_node <- insert p n cached_node
            match cached_node with
            | Leaf (_,v,_,_,_,_) -> v.Value <- ValueNone
            | _ -> failwith "Item.get failed"         


        member this.Update(pred_trim: Node<'T> -> bool, pred_dense: Node<'T> -> bool, set_value: Node<'T> -> 'T) =
            update n k root pred_trim pred_dense set_value


        member this.Item
            with get (x:double, y:double) =
                let p = Vector2(float32 x, float32 y)
                cached_node <- traverse_retain p cached_node
                match cached_node with
                | Leaf (_,v,_,_,_,_) -> v.Value
                | _ -> failwith "Item.get failed"

            and set (x:double, y:double) value =
                let p = Vector2(float32 x, float32 y)
                cached_node <- traverse_retain p cached_node
                match cached_node with
                | Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome value
                | _ -> failwith "Item.get failed"         

        member this.Item
            with get (p:Vector2) =
                cached_node <- traverse_retain p cached_node
                match cached_node with
                | Leaf (_,v,_,_,_,_) -> v.Value
                | _ -> failwith "Item.get failed"

            and set (p:Vector2) value =
                cached_node <- traverse_retain p cached_node
                match cached_node with
                | Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome value
                | _ -> failwith "Item.get failed"         

                    
        member this.Item
            with get(i:int,j:int) =
                match (iterate i j this.dX this.dY cached_node) with
                | Leaf (_,v,_,_,_,_) -> v.Value.Value
                | Node (_,c,_,_,_,_) ->
                    let mutable _n = 0
                    let mutable _t = Operators.Unchecked.defaultof<'T>
                    iterate_sum add &_n &_t cached_node
                    div _t (double _n)                    
                // | Empty -> valueof cached_node
                | Empty ->                
                    let mutable _n = 0
                    let mutable _t = Operators.Unchecked.defaultof<'T>
                    iterate_sum add &_n &_t cached_node    // if current node is EMPTY use the values of rest Leafs of quadant(?)
                    div _t (double _n)                    
                // | Empty -> failwith "should always traverse to a leaf node"
                // | _ -> failwith "should always traverse to a leaf node"

            and set(i:int,j:int) value =
                match (iterate i j this.dX this.dY cached_node) with
                | Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome value
                | _ -> morph root cached_node add div 
                // | _ -> failwith "should always traverse to a leaf node"

        member this.MapTo(x:double, y:double) =
            // cached_node <- traverse_map (Vector2(float32 x, float32 y)) cached_node
            // cached_node
            // traverse_map (Vector2(float32 x, float32 y)) root
            traverse_closest (Vector2(float32 x, float32 y)) root

        member this.MapTo(p:Vector2) =
            // cached_node <- traverse_map p cached_node
            // cached_node
            // traverse_map p root
            traverse_closest p root

        member this.Iter (fn:Node<'T> -> unit) = iter fn root

        /// Experimental method, DOT NOT take for granted that it works...
        member this.IterParallel (num_threads:int) (fn:Node<'T> -> unit) =
            match num_threads with
            | 1 ->
                iter fn root
            | 2 ->
                let c = children root
                let t0 = task_new (fun _ -> iter fn c[0]; iter fn c[1])
                let t1 = task_new (fun _ -> iter fn c[2]; iter fn c[3])
                t0.Wait()
                t1.Wait()
            | 3 ->
                let c = children root
                let t0 = task_new (fun _ -> iter fn c[0])
                let t1 = task_new (fun _ -> iter fn c[1])
                let t2 = task_new (fun _ -> iter fn c[2]; iter fn c[3])
                t0.Wait()
                t1.Wait()
                t2.Wait()
            | _ ->
                let c = children root
                let t0 = task_new (fun _ -> iter fn c[0])
                let t1 = task_new (fun _ -> iter fn c[1])
                let t2 = task_new (fun _ -> iter fn c[2])
                let t3 = task_new (fun _ -> iter fn c[3])
                t0.Wait()
                t1.Wait()
                t2.Wait()
                t3.Wait()

    /// Builds a Quadtree out of a filled stencil
    /// The values of the Leafs are undefined
    let ofStencil<'T> N k (v_min:Vector2) (v_max:Vector2) (stencil:BitArray) =
        let quadtree = Root<'T>(N,k,v_min,v_max)
        quadtree.Stencil <- stencil        
        for i in 0..N-1 do
            for j in 0..N-1 do
                let v = GridGeneration2D.to_cartesian_system i j N v_min v_max
                if stencil[i*N+j] then
                    quadtree.Put(double v.X, double v.Y, ValueNone)
        quadtree       

    // /// sets initial values at the Leaf s of a built Quadtree
    // let init (value:'T) (quadtree:Root<'T>) =
    //     let N = quadtree.Rank
    //     let v_min = quadtree.Vmin
    //     let v_max = quadtree.Vmax
    //     let stencil = if quadtree.Stencil <> null then quadtree.Stencil else failwith "Quadtree must have initialized stencil"
    //     for i in 0..N-1 do
    //         for j in 0..N-1 do
    //             let v = GridGeneration2D.to_cartesian_system i j N v_min v_max
    //             if stencil[i*N+j] then
    //                 quadtree[double v.X, double v.Y] <- value
    //             //     quadtree.Put(double v.X, double v.Y, ValueSome value)
    //     quadtree
        
    // let kindof dx dy (u:Node<'T>) =
    //     // let u = quadtree.Cached_node
    //     // let dx = quadtree.dX
    //     // let dy = quadtree.dY
    //     let b = iterate -1 0 dx dy u
    //     let d = iterate 0 -1 dx dy u
    //     // let e = iterate 0 0 dx dy u
    //     let f = iterate 0 1 dx dy u
    //     let h = iterate 1 0 dx dy u

    //     match (b,d,u,f,h) with
    //     | _,_,Empty,_,_ -> External
    //     | Leaf _, Leaf _, Leaf _, Leaf _, Leaf _ -> Internal
    //     | _,_,_,_,_ -> Boundary

        
    let fill_scanlines_from_bits N (v_min:Vector2) (v_max:Vector2) (bits:BitArray) =
        let dx = (v_max.X - v_min.X) / float32 N
        let dy = (v_max.Y - v_min.Y) / float32 N
        let dr = Vector2(dx,dy)
        // let vs = ResizeArray<Vector2>(1024)
        // let tree = Root<byte>(N, 0, v_min, v_max)

        let center = GridGeneration2D.center

        // for i in 0..N-1 do
        //     for j in 0..N-1 do
        //         if bits[i*N+j] then
        //             let v = GridGeneration2D.to_cartesian_system i j N v_min v_max
                    // tree.Insert(double v.X, double v.Y)
                    // vs.Add(v)
                            
        // let vs = vs.ToArray()

        let mutable i = 0
        while i < N do
            let (a,b) = GridGeneration2D.measure_range bits N i
            let mutable fill = GridGeneration2D.fill_line_check bits N i

            let collisions = GridGeneration2D.measure_marching_rows bits N i
            match collisions with
            | GridGeneration2D.Zero -> ()

            | GridGeneration2D.Odd when i > 0 && i < N - 1 ->                
                for j in 0..N-1 do
                    let upper_row = bits[(i-1)*N+j]
                    let lower_row = bits[(i+1)*N+j]
                    // bits[i*N+j] <- bits[i*N+j] || (upper_row || lower_row)
                    // bits[i*N+j] <- bits[i*N+j] || upper_row
                    bits[i*N+j] <- bits[i*N+j] || lower_row
                
            | GridGeneration2D.Odd -> () // ignore first line, keep only the upper boundaries
                
            | GridGeneration2D.Even ->
                let mutable j = a
                while j <= b do
                    if bits[i*N+j] then
                        while bits[i*N+j] do j <- j + 1  // advance
                        j <- j - 1
                        fill <- not fill
                    
                    if fill then bits[i*N+j] <- true
                    j <- j + 1
            i <- i + 1
        // (vs,tree,bits)
        bits


    let fill_scanlines N (v_min:Vector2) (v_max:Vector2) (boundaries:Vector2[]) (bits:BitArray) =
        let dx = (v_max.X - v_min.X) / float32 N
        let dy = (v_max.Y - v_min.Y) / float32 N
        let dr = Vector2(dx,dy)
        // let vs = ResizeArray<Vector2>(1024)
        // let tree = Root<byte>(N, 0, v_min, v_max)

        let center = GridGeneration2D.center

        let rec subdivide (a:Vector2) (b:Vector2) =
            // if abs(a.Y - b.Y) >= abs(dy) || abs(a.X - b.X) >= abs(dx) || (b - a).Length() >= dr.Length() then
            if (b - a).Length() >= dr.Length() then
                let c = center a b
                subdivide a c
                subdivide c b       
            else
                let c = center a b
                // tree.Insert(double a.X, double a.Y)
                // tree.Insert(double c.X, double c.Y)
                // tree.Insert(double b.X, double b.Y)
                // vs.Add(a)
                // vs.Add(c)            
                // vs.Add(b)
                let (ia,ja) = GridGeneration2D.to_stencil_system N a v_min v_max 
                let (ic,jc) = GridGeneration2D.to_stencil_system N c v_min v_max 
                let (ib,jb) = GridGeneration2D.to_stencil_system N b v_min v_max 
                bits[ia*N+ja] <- true
                bits[ic*N+jc] <- true
                bits[ib*N+jb] <- true

        // printfn "start subdividing"
        for i in 1..boundaries.Length-1 do
            let a = boundaries[i-1]
            let b = boundaries[i-0]
            subdivide a b

        // printfn "constructing boundaries quadtree"
        // for v in vs do
        //     tree.Insert(double v.X, double v.Y)

        // let vs = tree.AsPoints()
        // let vs = vs.ToArray()
                
        let mutable i = 0
        while i < N do
            let (a,b) = GridGeneration2D.measure_range bits N i
            let mutable fill = GridGeneration2D.fill_line_check bits N i
            // let mutable fill = true

            let collisions = GridGeneration2D.measure_marching_rows bits N i
            match collisions with
            | GridGeneration2D.Zero -> ()

            | GridGeneration2D.Odd when i > 0 && i < N - 1 ->                
                for j in 0..N-1 do
                    let upper_row = bits[(i-1)*N+j]
                    let lower_row = bits[(i+1)*N+j]
                    ()
                    bits[i*N+j] <- bits[i*N+j] || (upper_row || lower_row)
                    // bits[i*N+j] <- bits[i*N+j] || upper_row
                    // stencil[i*N+j] <- stencil[(i-1)*N+j] // copy the upper row
                
            | GridGeneration2D.Odd -> () // ignore first line, keep only the upper boundaries

            // | Even when collisions = 2 && i > 0 && i < N-1 ->
            //     for j in 0..N-1 do
            //         let upper_row = bits[(i-1)*N+j]
            //         let lower_row = bits[(i+1)*N+j]
            //         ()
                    // bits[i*N+j] <- bits[i*N+j] || (upper_row || lower_row)
                    // bits[i*N+j] <- bits[i*N+j] || upper_row
                // for j in 0..N-1 do stencil[i*N+j] <- stencil[(i-1)*N+j] // copy the upper row
                
            | GridGeneration2D.Even ->
                let mutable j = a
                while j <= b do
                    if bits[i*N+j] then
                        while bits[i*N+j] do j <- j + 1  // advance
                        j <- j - 1
                        fill <- not fill
                    
                    if fill then bits[i*N+j] <- true
                    j <- j + 1
            i <- i + 1
        // (vs,tree,bits)
        bits


    let fill_raycast N (v_min:Vector2) (v_max:Vector2) (boundaries:Vector2[]) (bits:BitArray) =
        let dx = (v_max.X - v_min.X) / float32 N
        let dy = (v_max.Y - v_min.Y) / float32 N
        let dr = Vector2(dx,dy)
        let vs = ResizeArray<Vector2>(1024)
        let tree = Root<byte>(N, 0, v_min, v_max)

        let center = GridGeneration2D.center
            
        let rec subdivide (a:Vector2) (b:Vector2) =
            // if abs(a.Y - b.Y) >= abs(dy) || abs(a.X - b.X) >= abs(dx) || (b - a).Length() >= dr.Length() then
            if (b - a).Length() >= dr.Length() / 4.f then
                let c = center a b
                subdivide a c
                subdivide c b       
            else
                let c = center a b
                tree.Insert(double a.X, double a.Y)
                tree.Insert(double b.X, double b.Y)
                tree.Insert(double c.X, double c.Y)
                vs.Add(a)
                vs.Add(c)            
                vs.Add(b)
        
        // printfn "start subdividing"
        for i in 1..boundaries.Length-1 do
            let a = boundaries[i-1]
            let b = boundaries[i-0]
            subdivide a b

        // printfn "constructing boundaries quadtree"
        // for v in vs do
        //     tree.Insert(double v.X, double v.Y)

        // let vs = tree.AsPoints()
        let vs = vs.ToArray()

        printfn "start raycasting, vs.len: %d" (vs.Length)
        for I in 1..vs.Length-1 do
            let a = vs[I-1]
            let b = vs[I-0]
            let c = center a b
            let n = Vector2((b - a).Y, -(b - a).X)
            // let mutable r = c + n
            let (i,j) = GridGeneration2D.to_stencil_system N c v_min v_max 
            bits[i*N+j] <- true
            let i' = sign(n.Y)
            let j' = sign(n.X)

            // let mutable ii = i
            let mutable ii = i + i'
            let mutable jj = j + j'
            let mutable r = GridGeneration2D.to_cartesian_system ii jj N v_min v_max
            let mutable J = 1

            // printfn "i: %d" I
            while not (contains r tree.Root) && J < N do
                // let (ii,jj) = GridGeneration2D.to_stencil_system N r v_min v_max 
                if (ii >= 0 && ii < N && jj >= 0 && jj < N) then
                    bits[ii*N+jj] <- true
                // ii <- ii + i'
                // jj <- jj + j'
                // r <- GridGeneration2D.to_cartesian_system ii jj N v_min v_max
                // r <- r + (dr / dr.Length())
                r <- r + dr
                let (_i,_j) = GridGeneration2D.to_stencil_system N r v_min v_max
                ii <- _i
                jj <- _j
                J <- J + 1              
        (vs,tree,bits)

            
    let normals N (v_min:Vector2) (v_max:Vector2) (boundaries:Vector2[]) =
        let dx = (v_max.X - v_min.X) / float32 N
        let dy = (v_max.Y - v_min.Y) / float32 N
        let dr = Vector2(dx,dy)
        let vs = ResizeArray<Vector2>(1024)
        let norms = ResizeArray<Vector4>(1024)

        let center = GridGeneration2D.center
            
        let rec subdivide (a:Vector2) (b:Vector2) =
            // if abs(a.Y - b.Y) >= abs(dy) || abs(a.X - b.X) >= abs(dx) then
            if (b - a).Length() >= dr.Length() / 2.f then
                let c = center a b
                subdivide a c
                subdivide c b       
            else
                let c = center a b
                vs.Add(a)
                vs.Add(b)

        for i in 1..boundaries.Length-1 do
            let a = boundaries[i-1]
            let b = boundaries[i-0]
            subdivide a b
            
        let vs = vs.ToArray()
        for I in 1..vs.Length-1 do
            let a = vs[I-1]
            let b = vs[I-0]
            let c = center a b
            let n = Vector2((b - a).Y, -(b - a).X)
            norms.Add(Vector4(c.X, c.Y, n.X, n.Y))
        norms.ToArray()


    /// uses the fill_scanlines algorithm as the default to create the internal nodes 
    let ofBoundaries<'T> (N:int) k (boundary_points:Vector2[]) =
        let (v_min,v_max) = GridGeneration2D.bounds boundary_points
        BitArray(N*N)
        |> fill_scanlines N v_min v_max boundary_points
        |> ofStencil<'T> N k v_min v_max        

    /// uses the fill_scanlines algorithm as the default to create the internal nodes 
    let ofBits<'T> (N:int) k v_min v_max (bits:BitArray) =
        bits
        |> fill_scanlines_from_bits N v_min v_max
        |> ofStencil<'T> N k v_min v_max        


    // /// map the x,y coordinates to a tree, when they are not included in leafs
    // let rec map (node:Node<'T>) (x':double) (y':double) add div =
    //     match node with
    //     | Node (p,_,_,_,v_min,v_max) when not (intersect (Vector2(float32 x', float32 y')) v_min v_max) ->
    //         let mutable _n = 0
    //         let mutable _t = Operators.Unchecked.defaultof<'T>

    //         iterate_sum add &_n &_t p
    //         printfn "_t: %A" _t
    //         div _t (double _n)
            
    //     | Node (_,c,_,l,v_min,v_max) ->   // traverse forward 
    //         let mutable idx = 0
    //         let p = Vector2(float32 x', float32 y')
    //         let o = v_min + (v_max - v_min) / 2f
    //         idx <- idx + if p.X < o.X then 0 else 1
    //         idx <- idx + if p.Y > o.Y then 0 else 2

    //         if idx < 0 || idx > 3 then failwith "improper idx value"

    //         match c[idx] with
    //         | Empty ->
    //             let mutable _n = 0
    //             let mutable _t = Operators.Unchecked.defaultof<'T>

    //             iterate_sum add &_n &_t node
    //             div _t (double _n)
                
    //         | _ ->
    //             map c[idx] x' y' add div              

    //     | Leaf (p,v,_,_,v_min,v_max) when not (intersect (Vector2(float32 x', float32 y')) v_min v_max) ->
    //         let mutable _n = 0
    //         let mutable _t = Operators.Unchecked.defaultof<'T>

    //         iterate_sum add &_n &_t p
    //         printfn "_t: %A" _t
    //         div _t (double _n)
            
        
    //     | Leaf (_,v,_,_,v_min,v_max) -> v.Value.Value

    //     | Empty -> failwith "map traversed to empty node"


       
                   
