
open System
open SE.Core
open SE.Spatial
open SE.ECS

open System.Numerics
open BenchmarkDotNet.Attributes
open BenchmarkDotNet.Running
open BenchmarkDotNet.Jobs
open FSharp.Data.UnitSystems.SI

[<SimpleJob>]
type QuadtreeBenchmarks() =
    let [<Literal>] N' = 200
    let [<Literal>] L = 10
    let [<Literal>] k = 2
    let [<Literal>] path = "./cool_image_00.png"
    let (!) (u:Quadtree.Node<'T>) = Quadtree.valueof u
    let pos = Quadtree.center

    let (bits,N,v_min,v_max) = SE.Renderer.Imaging.get_pixels N' path

    // let vmin = Vector3.Zero
    // let vmax = Vector3.One
    let rnd = System.Random.Shared
    // let vs  = Array.init 300_000 (fun _ -> float32(rnd.NextDouble()) * Vector3.One)

    // let tree_old = new Quadtree.Root<uint>(N, k, vmin, vmax)
    // let tree_new = new QuadtreeFlat.Quadtree<uint>(N, k, vmin, vmax)
    let tree = Quadtree.ofStencil<uint> N k v_min v_max bits
    let tree_flatten = QuadtreeFlatten.ofStencil<uint> N k v_min v_max bits
    do
        tree.Iter (fun u ->
            match u with
            | Quadtree.Boundary & Quadtree.Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome (entity() |> set true |> set 10 |> set 0.1 |> set 10u)
            | Quadtree.Internal & Quadtree.Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome (entity() |> set false |> set 40 |> set 0.4 |> set 20u)
            | _ -> ()
        )
        
        tree_flatten.Iter (fun t i ->
            let u = &t[i]
            match u.bounds with
            | QuadtreeFlatten.Bounds.Boundary -> u.value <- entity() |> set true |> set 10 |> set 0.1 |> set 10u
            | QuadtreeFlatten.Bounds.Internal -> u.value <- entity() |> set false |> set 40 |> set 0.4 |> set 20u
            | _ -> ()            
        )
    
    let vs = tree.AsPoints()
    let rs  = Array.init (vs.Length) (fun _ ->
        let x = v_min.X + float32(rnd.NextDouble()) * (v_max.X - v_min.X) 
        let y = v_min.Y + float32(rnd.NextDouble()) * (v_max.Y - v_min.Y) 
        Vector2.Clamp(Vector2(x,y), v_min, v_max)
    )

    
    [<Benchmark>]
    member this.BuildQuadtree () =
        let tree = Quadtree.ofBits<uint> N k v_min v_max bits
        tree.Iter (fun u ->
            match u with
            | Quadtree.Boundary & Quadtree.Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome 10u
            | Quadtree.Internal & Quadtree.Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome 20u
            | _ -> ()
        )
        
    [<Benchmark>]
    member this.BuildFlatQuadtree () =
        let tree = QuadtreeFlatten.ofStencil<uint> N k v_min v_max bits
        tree.Iter (fun t i ->
            let u = &t[i]
            match u.bounds with
            | QuadtreeFlatten.Bounds.Internal -> u.value <- 10u
            | QuadtreeFlatten.Bounds.External -> u.value <- 20u
            | _ -> ()
        )
       

    [<Benchmark>]
    member this.MapClosestQuadtree() =
        for r in rs do
            match tree.MapTo r with            
            | Quadtree.Leaf _ & Quadtree.Boundary -> ()
            | Quadtree.Leaf _ & Quadtree.Internal -> ()
            | _ -> ()
      
    [<Benchmark>]
    member this.MapClosestQuadtreeFlat() =
        for r in rs do
            match tree_flatten.MapTo(r).bounds with
            | QuadtreeFlatten.Bounds.Boundary -> ()
            | QuadtreeFlatten.Bounds.Internal -> ()
            | _ -> ()

    // [<Benchmark>]
    // member this.InitQuadtree() =
    //     tree.Iter (fun u ->
    //         match u with
    //         | Quadtree.Boundary & Quadtree.Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome (entity() |> set true |> set 10 |> set 0.1 |> set 10u)
    //         | Quadtree.Internal & Quadtree.Leaf (_,v,_,_,_,_) -> v.Value <- ValueSome (entity() |> set false |> set 40 |> set 0.4 |> set 20u)
    //         | _ -> ()
    //     )

      
    // [<Benchmark>]
    // member this.InitQuadtreeFlat() =
    //     tree_flatten.Iter (fun i ->
    //         let u = &tree_flatten[i]
    //         match u.bounds with
    //         | QuadtreeFlatten.Bounds.Boundary -> u.value <- entity() |> set true |> set 10 |> set 0.1 |> set 10u
    //         | QuadtreeFlatten.Bounds.Internal -> u.value <- entity() |> set false |> set 40 |> set 0.4 |> set 20u
    //         | _ -> ()            
    //     )

    // [<Benchmark>]
    // member this.UpdateQuadtree() =
    //     tree.Update((fun _ -> false), (fun _ -> true), (fun _ -> 0u))
      
    // [<Benchmark>]
    // member this.UpdateQuadtreeFlatten() =
    //     tree_flatten.Update((fun _ -> false), (fun _ -> true), (fun _ -> 0u))
      

    [<Benchmark>]
    member this.IterTree() =
        tree.Iter (fun u ->
            let B = Components.get<bool>()
            let I = Components.get<int>()
            let F = Components.get<double>()
            match u with
            | Quadtree.Leaf (_,v,_,_,_,_) & Quadtree.Boundary ->
                let b = B[v.Value.Value]
                let i = I[v.Value.Value]
                let f = F[v.Value.Value]
                ()
            | _ -> ()
        )

    [<Benchmark>]
    member this.IterTreeFlatten() =
        tree_flatten.Iter (fun t i ->
            let B = Components.get<bool>()
            let I = Components.get<int>()
            let F = Components.get<double>()
            let u = t[i]
            let b = B[u.value]
            let i = I[u.value]
            let f = F[u.value]
            ()
        )

    [<Benchmark>]
    member this.IterTreeParallel() =
        tree.IterParallel 4 (fun u ->
            let B = Components.get<bool>()
            let I = Components.get<int>()
            let F = Components.get<double>()
            match u with
            | Quadtree.Leaf (_,v,_,_,_,_) & Quadtree.Internal ->
                let i  = u[-1,0]
                let i' = u[+1,0]
                let j  = u[0,-1]
                let j' = u[0,+1]

                let x1 = double (pos u - pos i).X
                let y1 = double (pos u - pos j).Y

                let x2 = double (pos i' - pos u).X
                let y2 = double (pos j' - pos u).Y

                F[tree[Quadtree.center u].Value] <- 
                    (2./(x1*(x1+x2))*F[!i] + 2./(x2*(x1+x2))*F[!i'] +
                    2./(y1*(y1+y2)) *F[!j] + 2./(y2*(y1+y2))*F[!j']) /
                    (2./(x1*x2) + 2./(y1*y2))
            | _ -> ()
        )

    [<Benchmark>]
    member this.IterTreeFlattenParallel() =
        tree_flatten.IterParallel 4 (fun t ni ->
            let B = Components.get<bool>()
            let I = Components.get<int>()
            let F = Components.get<double>()
            let u = t[ni]
            match u.bounds with
            | QuadtreeFlatten.Bounds.Internal -> 
                let i  = t[ni, -1,0]
                let i' = t[ni, +1,0]
                let j  = t[ni, 0,-1]
                let j' = t[ni, 0,+1]

                let x1 = double (u.Center - i.Center).X
                let y1 = double (u.Center - j.Center).Y

                let x2 = double (i'.Center - u.Center).X
                let y2 = double (j'.Center - u.Center).Y

                F[t[u.Center].value] <- 
                    (2./(x1*(x1+x2))*F[!!i] + 2./(x2*(x1+x2))*F[!!i'] +
                    2./(y1*(y1+y2)) *F[!!j] + 2./(y2*(y1+y2))*F[!!j']) /
                    (2./(x1*x2) + 2./(y1*y2))
            | _ -> ()
        )


BenchmarkRunner.Run<QuadtreeBenchmarks>() |> ignore




