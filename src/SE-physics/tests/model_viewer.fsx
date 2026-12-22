#r "../bin/Debug/net10.0/SE-renderer.dll"
#r "../bin/Debug/net10.0/SE-core.dll"
#r "../bin/Debug/net10.0/SE-physics.dll"
// #r "../bin/Release/net10.0/SE-renderer.dll"
// #r "../bin/Release/net10.0/SE-core.dll"
// #r "../bin/Release/net10.0/SE-physics.dll"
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
    [|meshes[2]; meshes[4]; meshes[6]; meshes[8]|]
    
let anodes =
    anodes_meshes
    |> Array.map (fun a -> (N,k,a))
    |> ofMeshes<Entity> v_min v_max 
    
let cathodes_meshes = 
    [|meshes[3]; meshes[5]; meshes[7]; meshes[9]|]
    
let cathodes =
    cathodes_meshes
    |> Array.map (fun a -> (N,k,a))
    |> ofMeshes<Entity> v_min v_max 

let tree = 
    ofMesh<Entity> N k meshes[1]

let mesh = tree
let t_count = tree.GetCount()
printfn "t_count: %d" t_count


let inline vec3 (v:OpenTK.Mathematics.Vector3) =
    System.Numerics.Vector3(v.X, v.Y, v.Z)
    
let sw =
    System.Diagnostics.Stopwatch()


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
            |> set "electrolyte"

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

    singleton "jet" |> set (colorbars[Colormap.Jet].AsTexture(0.8f, 0.0f, 120.f, 460.f)) |> ignore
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

Systems.progress()


