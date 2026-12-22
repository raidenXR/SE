// #r "../bin/Debug/net10.0/SE-renderer.dll"
// #r "../bin/Debug/net10.0/SE-core.dll"
// #r "../bin/Debug/net10.0/SE-physics.dll"
#r "../bin/Release/net10.0/SE-renderer.dll"
#r "../bin/Release/net10.0/SE-core.dll"
#r "../bin/Release/net10.0/SE-physics.dll"
#r "nuget: OpenTK, 4.9.4"
#r "nuget: SkiaSharp, 2.88.6"
#r "nuget: ImGui.NET, 1.91.6.1"
#r "nuget: FFMPegCore, 5.4.0"
#r "nuget: Microsoft.Data.Sqlite, 10.0.12"


open OpenTK.Core
open OpenTK.Graphics
open OpenTK.Graphics.OpenGL4
open OpenTK.Windowing.Common
open OpenTK.Windowing.Common.Input
open OpenTK.Windowing.Desktop
open OpenTK.Windowing.GraphicsLibraryFramework

open System
open System.Numerics
open System.Runtime.InteropServices
open System.Runtime.CompilerServices
open FSharp.NativeInterop

open SkiaSharp
open ImGuiNET
open FFMpegCore
open FFMpegCore.Pipes

open SE
open SE.Core
open SE.ECS
open SE.Spatial
open SE.Spatial.OctreeFlatten
open SE.Renderer
open SE.Physics.ECS
open SE.Physics.ECS.Solver
open SE.Physics.ECS.Print
open SE.Physics.Visualization
open FSharp.Data.UnitSystems.SI.UnitSymbols

let [<Literal>] N = 130
let [<Literal>] L = 10
let [<Literal>] k = 3

type [<Struct>] Index = {idx:int}

// type MCase = | Cylinder | Cell
// let mcase = Cylinder

T <- 298.<K>
cathodeMetalPotential <- -0.25<V>
cathodeStandardPotential <- -0.8<V>
anodeMetalPotential <- 1.95<V>
anodeStandardPotential <- 0.49<V>
// a <- [|1.0; 1.0; 0.5; 0.5; 1.0|]
// a <- [|1.0; 1.0; 0.5; 0.5; 1.0|]
geometryScale <- 1.<m>
let mutable time = 0.0<s>
let mutable iteration = 0

let mutable dtime = DateTime.Now

let [<Literal>] iterations = 500
let [<Literal>] time_total = 5.0<s>
let dt = time_total / double iterations

// colorbars[Colormap.Jet].Bounds <- (1.f, 2.3f)

// Run only after all geometry has been inserted. This creates fresh ECS
// state for the final leaves and validates the resulting topology.
let initializeTree (tree: Octree<Entity>) (anodes:Octree<Entity>[]) (cathodes:Octree<Entity>[]) =
    let mutable i = 0
    tree.Iter (fun t ni ->
        let u = t[ni]
        let e =
            entity()
            |> set {phi = 0.0<V>}
            |> set {di = 1e-9<m^2/s>}
            |> set {v_min = u.v_min; v_max = u.v_max}
            |> set {Index.idx = i}

        // if u.v_min.Y = tree.Root.v_min.Y then
        //     e |> set Anode |> set (emptyBubble ()) |> ignore
        
        // if u.v_max.Y = tree.Root.v_max.Y then
        //     e |> set Cathode |> set (emptyBubble ()) |> ignore

        t[ni].value <- e
        i <- i + 1
    )

    // for anode in anodes do
    //     anode.Iter (fun t ni ->
    //         let u = tree.MapTo(t[ni].Center)
    //         match u.bounds with
    //         | Bounds.Boundary | Bounds.Internal ->
    //             u.value |> set Anode |> set (emptyBubble ()) |> ignore
    //         | _ -> ()
    //     )

    // for cathode in cathodes do
    //     cathode.Iter (fun t ni ->
    //         let u = tree.MapTo(t[ni].Center)
    //         match u.bounds with
    //         | Bounds.Boundary | Bounds.Internal ->
    //             u.value |> set Cathode |> set (emptyBubble ()) |> ignore
    //         | _ -> ()        
    //     )
    let tags = Collections.Generic.Dictionary<Entity, Electrode>()

    let collect kind (electrodeTree: Octree<Entity>) =
        electrodeTree.Iter (fun t ni ->
            let u = tree.MapTo(t[ni].Center)
            match u.bounds with
            | Bounds.Boundary | Bounds.Internal ->
                match tags.TryGetValue u.value with
                | true, existing when existing <> kind ->
                    failwithf "Entity 0x%06X maps to both electrodes" u.value
                | _ -> tags[u.value] <- kind
            | _ -> ()
        )

    for anode in anodes do collect Anode anode
    for cathode in cathodes do collect Cathode cathode

    // Ascending IDs avoid the broken out-of-order insertion path.
    for pair in tags |> Seq.sortBy (fun pair -> pair.Key) do
        pair.Key |> set pair.Value |> set (emptyBubble ()) |> ignore

    let (entities, nodes, litres, faces) =  frozenLeaves tree
    let frozen_leaves = {Entities = Entities(entities); Nodes = nodes; Litres = litres; Faces = faces}

    let concentrations = [|
        Array.create entities.Length 0.0<mol/L>
        Array.create entities.Length 0.0<mol/L>
        Array.create entities.Length 0.5<mol/L>
        Array.create entities.Length 0.5<mol/L>
        Array.create entities.Length 55.6<mol/L>
    |]

    let rates = [|
        Array.create entities.Length 0.0<mol/(L s)>
        Array.create entities.Length 0.0<mol/(L s)>
        Array.create entities.Length 0.0<mol/(L s)>
        Array.create entities.Length 0.0<mol/(L s)>
        Array.create entities.Length 0.0<mol/(L s)>
    |]

    entity()
    |> set tree
    |> set frozen_leaves
    |> set {c = concentrations}
    |> set {r = rates}
    |> ignore
    // validateState tree

let recolor<'T> conv e =
    let colorbar = colorbars[Entity.get<Colormap> e]
    let mesh = Entity.get<Mesh> e
    let tree = Entity.get<Octree<Entity>> e
    let T = Components.get<'T>()
    let L = mesh.L
    match L with
    | 7 ->
        let vertices = mesh.vertices.AsSpan()
        let nodes = tree.Nodes
        // printfn "vertices: %d, nodes: %d" (vertices.Length/7) (get<int> e)
        let mutable phiMin = Double.MaxValue
        let mutable phiMax = Double.MinValue
        tree.Iter (fun t i ->
            phiMin <- min phiMin (conv T[t[i].value])
            phiMax <- max phiMax (conv T[t[i].value])
        )
        colorbar.Bounds <- (float32 phiMin, float32 phiMax)
        
        let mutable i = 0
        for u in nodes do
            if u.flag = Flag.Leaf then
                let p = u.Center
                let c = colorbar[conv T[u.value]]
                vertices[i*L + 0] <- p.X
                vertices[i*L + 1] <- p.Y
                vertices[i*L + 2] <- p.Z
                vertices[i*L + 3] <- c.X
                vertices[i*L + 4] <- c.Y
                vertices[i*L + 5] <- c.Z
                vertices[i*L + 6] <- c.W
                i <- i + 1        
        
        if i * 7 <> vertices.Length then
            failwithf "Point mesh has %d vertices, but tree traversal produced %d"
                (vertices.Length / 7) i

    | 10 ->
        let vertices = mesh.vertices.AsSpan()
        let v = &MemoryMarshal.GetReference(vertices)
        let len = mesh.vertices.Length / L
        for i in 0..len-1 do
            let p = Unsafe.As<float32,Numerics.Vector3>(&Unsafe.Add(&v, i*L))
            // let n = Unsafe.As<float32,Numerics.Vector3>(&Unsafe.Add(&v, i*L + 3))
            let u = tree.MapTo(p)
            let c = match u.flag with
                    | Flag.Leaf -> colorbar[conv T[u.value]]
                    | _ -> Unsafe.As<float32,Numerics.Vector4>(&Unsafe.Add(&v, i*L + 6))

            vertices[i*L + 6] <- c.X
            vertices[i*L + 7] <- c.Y
            vertices[i*L + 8] <- c.Z
            vertices[i*L + 9] <- c.W
    | _ ->
        failwith "Not valid mesh.L value"


let path =
    "../../../resources/models/cell_clone_exploded.gltf"

let meshes =
    use gltf = new GLTF.Deserializer(path)
    gltf.ReadMeshesParallel()

// let electrodes =
    // meshes[meshes.Length-8..]

let (v_min,v_max) =
    meshes
    |> RGeometry.meshes_bounds

printfn "v_min: %A" v_min
printfn "v_max: %A" v_max
printfn "meshes.count: %d" meshes.Length
    
let anodes_meshes =
    [|meshes[2]; meshes[4]; meshes[7]; meshes[9]|]
    
let anodes =
    anodes_meshes
    |> Array.map (fun a -> (N,k,a))
    |> ofMeshes<Entity> v_min v_max 
    
let cathodes_meshes = 
    [|meshes[3]; meshes[5]; meshes[6]; meshes[8]|]
    
let cathodes =
    cathodes_meshes
    |> Array.map (fun a -> (N,k,a))
    |> ofMeshes<Entity> v_min v_max 

let tree = 
    ofMesh<Entity> N k meshes[1]
    // let mutable b = tubes.Stencil

    // for a in anodes do
    //     b <- b.Or(a.Stencil)

    // for c in cathodes do
    //     b <- b.Or(c.Stencil)

    // ofStencil<Entity> N k v_min v_max (electrolyte.Stencil.And(b.Not())) 
    // electrolyte

let mesh = tree
let next = copy tree
let t_count = tree.GetCount()
printfn "t_count: %d" t_count

// Put may have collapsed geometry; initialize only the final leaves.
// Tags use AABB contact with root zmin/zmax, not the original insertion index.
initializeTree mesh anodes cathodes
initializeTree next anodes cathodes
mesh.AssignFlags()
next.AssignFlags()

let mutable mesh_q = mesh.GetValues()
let mutable next_q = next.GetValues()
let mutable sw_dt = ""
let mutable sw_dw_total = TimeSpan()
let mutable sw_dw_total_str = ""
printfn "next.count: %d, next.count: %d" (mesh.GetCount()) (next.GetCount())

do
    let hashset = System.Collections.Generic.HashSet<Entity>(mesh_q)
    for e in next_q do
        if not (hashset.Add e) then failwith "not distict nodes"
    

let mutable current, destination = mesh, next
let initialDissolved, initialAttached, initialDetached = gasInventory H2 current
let initialH2 = initialDissolved + initialAttached + initialDetached
    


let inline vec3 (v:OpenTK.Mathematics.Vector3) =
    System.Numerics.Vector3(v.X, v.Y, v.Z)
    
let sw =
    System.Diagnostics.Stopwatch()


let rotation =
    match path with
    | GLTF.IsTxt -> System.Numerics.Quaternion.CreateFromYawPitchRoll(2.f, 2.f, 1.f) |> System.Numerics.Matrix4x4.CreateFromQuaternion        
    | GLTF.IsPly -> System.Numerics.Quaternion.CreateFromYawPitchRoll(0.f, 0.f, 0.f) |> System.Numerics.Matrix4x4.CreateFromQuaternion        
    // | GLTF.IsGltf -> System.Numerics.Quaternion.CreateFromYawPitchRoll(0.1f, 0.2f, 0.1f) |> System.Numerics.Matrix4x4.CreateFromQuaternion        
    | _ -> System.Numerics.Quaternion.CreateFromYawPitchRoll(0.f, 0.f, 0.f) |> System.Numerics.Matrix4x4.CreateFromQuaternion        

let scale =
    match path with
    | GLTF.IsTxt -> 0.2f
    | GLTF.IsPly -> 10.f
    | GLTF.IsGltf -> 4.f
    | _ -> 1.f
      

// rendering trait
let solid = prefab3 (IBody()) (UpdateColors()) (OpenTK.Mathematics.Matrix4.CreateScale scale)
let fluid = prefab3 (IPoints()) (UpdateColors()) (OpenTK.Mathematics.Matrix4.CreateScale scale)
let visual VT mesh e = e |> set (VertexBuffer.create VT mesh) |> set mesh |> set true

// write the UI here
SE_UI.Shared.OnRender (fun _ ->
    let camera = SE_Window.Shared.Camera
    let mutable p = vec3(camera.Position)
    let mutable v = vec3(camera.GetView())
    let viewport_size = ImGui.GetMainViewport().Size

    // Position at left edge
    ImGui.SetNextWindowPos(System.Numerics.Vector2(0.f, 0.f))
    ImGui.SetNextWindowSize(System.Numerics.Vector2(280.f, 260.f))

    ImGui.Begin("Panel") |> ignore
    ImGui.SetWindowFontScale(1.2f)
    ImGui.InputFloat3("pos:  ", &p) |> ignore
    ImGui.Text($"count: {update_count}")
    ImGui.Text($"timer dt:   {sw_dt}")
    ImGui.Text($"total time: {sw_dw_total_str}")

    let dissolved, attached, detached = gasInventory H2 current
    let _, oxygenAttached, oxygenDetached = gasInventory O2 current
    let total = dissolved+attached+detached
    let netNormalVolume = normalGasVolume (total-initialH2)
    ImGui.Text($"H2(gas) Total mL: {(formatPower(float netNormalVolume * 1000.))}")
    
    let mesh = Components.get<bool>().Entries
    let mesh_names = Components.get<string>().Entries
    for i in 0..mesh_names.Length-1 do
        ImGui.Checkbox(mesh_names[i], &mesh[i]) |> ignore
    ImGui.End()
)

update_bool <- true
system OnLoad [] opengl_load  // load resources
system OnValidate [] keybinds  // controls
system OnExit [] release_resources  // clear all resources

system PreRender [typeof<Texture>] redraw_textures
system PreRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IBody>] redraw_bodies
system PreRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IPoints>] redraw_points

system OnRender [] render_ui
system OnRender [typeof<Texture>] render_textures
system OnRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IBody>] render_bodies
system OnRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IPoints>] render_points

system PostRender [] swap_buffers 

system OnLoad [] (fun _ ->
    let wnd = SE_Window.Shared
    
    let e = singleton "electrolyte"
            |> fluid |> visual VT2 (Mesh.points(mesh.GetCount())) |> set tree |> set (tree.GetCount()) |> set Colormap.Jet
            |> set $"electrolyte: {mesh.GetCount()} / {mesh.GetTotalCount()}"

    recolor<Phi> (fun p -> float p.phi) e
    VertexBuffer.update (get<VertexBuffer> e) (get<Mesh> e)          

    // cell
    for i in 0..anodes.Length-1 do
        singleton $"anode_{i}"
        |> solid |> visual VT1 anodes_meshes[i] |> set Colormap.Gray
        |> set $"anode_{i}"
        |> ignore

    for i in 0..cathodes.Length-1 do
        singleton $"cathode_{i}"
        |> solid |> visual VT1 cathodes_meshes[i] |> set Colormap.Gray
        |> set $"cathode_{i}"
        |> ignore

    singleton "jet" |> set Colormap.Jet |> set (colorbars[Colormap.Jet].AsTexture(0.8f, 0.0f, 120.f, 460.f)) |> ignore
    // entity() |> set (colormaps[Colormap.Gray].AsTexture(0.8f, -0.8f, 120.f, 460.f)) |> ignore    

    let p = tree.Root.Center    
    let wnd = SE_Window.Shared
    wnd.Camera.Position <- OpenTK.Mathematics.Vector3(p.X, p.Y, p.Z)
    wnd.Camera.Speed <- wnd.Camera.Speed * 0.1f

    // for i in 0..meshes.Length-1 do
    //     let name = sprintf "body_%d:" i
    //     singleton name |> fluid |> visual VT1 meshes[i] |> ignore
    //     mesh_names.Add name

    let p = v_min + (v_max - v_min) / 2.f
    wnd.Camera.Position <- OpenTK.Mathematics.Vector3(p.X, p.Y, p.Z)
)


// system PostLoad [] (fun _ ->
//     printfn "Ri.count: %d" (Components.get<Rates>().Count)
//     printfn "Di.count: %d" (Components.get<Di>().Count)
//     printfn "Phi.count: %d" (Components.get<Phi>().Count)

//     let meshes = Components.get<Mesh>()
//     let mutable i = 1
//     for e in meshes.Entities do
//         if has<IBody> e then
//             e |> set (sprintf "body_%d:" i) |> ignore
            
//         if has<IPoints> e then
//             e |> set (sprintf "body_%d: %d/ %d" i ((get<Octree<Entity>> e).GetInternalCount()) ((get<Octree<Entity>> e).GetCount())) |> ignore
            
//         i <- i + 1        

//     // // color the anodes some color
//     // for i in 0..anodes_meshes.Length-1 do
//     //     recolor<Phi> (fun _ -> 0.3) (singleton $"anode_{i}")
        
//     // // color the cathodes some other color
//     // for i in 0..cathodes_meshes.Length-1 do
//     //     recolor<Phi> (fun _ -> 0.7) (singleton $"cathode_{i}")
// )

let mutable header = true


let header_p (mesh:Octree<Entity>) (next:Octree<Entity>) =
    printfn "tree_t leaves: %d; tree_t+1 leaves: %d" (mesh.GetCount()) (next.GetCount())
    printfn "Gas amounts are in mol; H2 net volume is in litres at %g°C and %gatm." (Solver.T-273.15<K>) (Solver.P/101325.0<Pa>)
    printfn "%12s | %16s | %16s | %16s | %16s | %16s | %16s | %16s"
        "Time (s)" "H2 dissolved" "H2 attached" "H2 detached" "H2 total (mol)"
        "Anode current" "Cathode Current" "H2(gas) total L"
    printfn "%s" (String.replicate 145 "-")


system OnUpdate [] (fun _ ->
    if update_count >= iterations then
        update_bool <- false
        Systems.quit()
    
    if update_bool then
        update_bool <- false
        task_new (fun _ ->
            sw.Restart()

            SolvePotential current |> ignore
            Step dt T updateReactionRates current destination
            // advanceBubbles dt current destination

            sw_dt <- string sw.Elapsed
            sw_dw_total <- sw_dw_total + sw.Elapsed
            sw_dw_total_str <- string sw_dw_total
            let previous = current
            current <- destination
            destination <- previous
            time <- time+dt

            if header then
                // Print.header mesh next
                printfn "dt: %g, iterations: %d, timespan: %g<s>" dt iterations time_total
                printfn "anode: %g, cathode: %g" anodeMetalPotential cathodeMetalPotential
                header_p current destination
                header <- false
                
                
            if iteration > 0 && iteration % 60 = 0 then
                let dissolved, attached, detached = gasInventory H2 current
                // let _, oxygenAttached, oxygenDetached = gasInventory O2 current
                let total = dissolved+attached+detached
                let netNormalVolume = normalGasVolume (total-initialH2)
                let anodeCurrent, cathodeCurrent = SolvePotential current
                printfn "%12.3f | %16s | %16s | %16s | %16s | %16s | %16s | %16s"
                    (float (time)) (formatPower(float dissolved)) (formatPower(float attached)) (formatPower(float detached))
                    (formatPower(float total)) (formatPower(float anodeCurrent)) (formatPower(float cathodeCurrent)) (formatPower(float netNormalVolume))
            iteration <- iteration + 1

            singleton "electrolyte"
            |> set current
            |> add<UpdateColors>
            |> recolor<Phi> (fun p -> float p.phi)

            singleton "jet"
            |> add<UpdateColors>
            |> ignore

            update_count <- update_count + 1
            update_bool <- true
        ) |> ignore        
)

system OnExit [] (fun _ ->
    let dissolved, attached, detached = gasInventory H2 current
    // let _, oxygenAttached, oxygenDetached = gasInventory O2 current
    let total = dissolved+attached+detached
    let netNormalVolume = normalGasVolume (total-initialH2)
    let anodeCurrent, cathodeCurrent = SolvePotential current
    printfn "%12.3f | %16s | %16s | %16s | %16s | %16s | %16s | %16s"
        (float (time)) (formatPower(float dissolved)) (formatPower(float attached)) (formatPower(float detached))
        (formatPower(float total)) (formatPower(float anodeCurrent)) (formatPower(float cathodeCurrent)) (formatPower(float netNormalVolume))
    printfn "Final currents: anode %.4g mA, cathode %.4g mA"
        (1e3* float anodeCurrent) (1e3* float cathodeCurrent)
    printfn "timelapse: %A" sw_dw_total_str
)

Systems.progress()


