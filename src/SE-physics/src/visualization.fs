namespace SE.Physics
open OpenTK.Core
open OpenTK.Graphics
open OpenTK.Graphics.OpenGL4
open OpenTK.Mathematics
open OpenTK.Windowing.Common
open OpenTK.Windowing.Common.Input
open OpenTK.Windowing.Desktop
open OpenTK.Windowing.GraphicsLibraryFramework

open System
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
open SE.Renderer

// module BuildTree =
//     open SE.Spatial.OctreeFlatten
//     open SE.Physics
//     open FSharp.Data.UnitSystems.SI.UnitSymbols
//     open Solver

//     // Run only after all geometry has been inserted. This creates fresh ECS
//     // state for the final leaves and validates the resulting topology.
//     let initializeTree (tree: Octree<Entity>) =
//         tree.Iter (fun t i ->
//             let u = t[i]
//             let e =
//                 entity()
//                 |> set {phi = 0.0<V>}
//                 |> set {di = 1e-6<m^2/s>}
//                 |> set {c = [|0.0<mol/L>; 0.0<mol/L>; 0.5<mol/L>; 0.5<mol/L>; 55.6<mol/L>|]}
//                 |> set {r = Array.zeroCreate<double<mol/(L s)>> Species}

//             if u.v_min.Z = tree.Root.v_min.Z then
//                 e |> set Anode |> set (emptyBubble ()) |> ignore
        
//             if u.v_max.Z = tree.Root.v_max.Z then
//                 e |> set Cathode |> set (emptyBubble ()) |> ignore
        
//             t[i].value <- e
//         )
//         Solver.validateState tree


// module BuildTreeECS =
//     open SE.Spatial.OctreeFlatten
//     open SE.Physics.ECS
//     open FSharp.Data.UnitSystems.SI.UnitSymbols
//     open Solver

//     // Run only after all geometry has been inserted. This creates the leaf
//     // entities and the tree entity holding the frozen leaves and species data.
//     let initializeTree (tree:Octree<Entity>) =
//         tree.Iter (fun t i ->
//             let u = t[i]
//             let e =
//                 entity()
//                 |> set {phi = 0.0<V>}
//                 |> set {di = 1e-6<m^2/s>}
//                 |> set {v_min = u.v_min; v_max = u.v_max}

//             if u.v_min.Z = tree.Root.v_min.Z then
//                 e |> set Anode |> set (emptyBubble ()) |> ignore

//             if u.v_max.Z = tree.Root.v_max.Z then
//                 e |> set Cathode |> set (emptyBubble ()) |> ignore

//             t[i].value <- e
//         )

//         // Leaves are created consecutively, so the AABB/Phi/Di slices are contiguous.
//         let (entities, nodes, litres, faces) = frozenLeaves tree
//         let frozen = {Entities = Entities(entities); Nodes = nodes; Litres = litres; Faces = faces}
//         let species (value: double<mol/L>) = Array.create entities.Length value

//         // Concentrations and rates are stored per species, then per dense leaf index.
//         entity()
//         |> set tree
//         |> set frozen
//         |> set {c = [| species 0.0<mol/L>; species 0.0<mol/L>; species 0.5<mol/L>; species 0.5<mol/L>; species 55.6<mol/L> |]}
//         |> set {r = Array.init Species (fun _ -> Array.create entities.Length 0.0<mol/(L s)>)}
//         |> ignore


module Visualization =
    let mutable update_count = 0
    let mutable update_bool = false
    let mutable wireframe_on = false

    type Enable = bool
    type UpdateColors = struct end
    type IPoints = struct end
    type IBody = struct end
    type ITree = struct end

    let mutable colorbars = Map[
        Colormap.Hot, new Colorbar(Colormap.Hot, 0., 1.)
        Colormap.Jet, new Colorbar(Colormap.Jet, 0., 1.)
        Colormap.Winter, new Colorbar(Colormap.Winter, 0., 1.)
        Colormap.Gray, new Colorbar(Colormap.Gray, 0., 1.)
        Colormap.Autumn, new Colorbar(Colormap.Autumn, 0., 1.)
    ]
    
    let [<Literal>] ss = "../../../resources/shaders/"

    let opengl_load (q:Entities) = 
        let wnd = SE_Window.Shared
        wnd.Camera.Speed <- 1.f
        wnd.CursorState <- CursorState.Grabbed

        wnd.Load()

        Shaders.load [
            "m_shader", ss + "shader.vert", ss + "shader.frag"
            "s_shader", ss + "shader.vert", ss + "solid.frag"
            "p_shader", ss + "particles.vert", ss + "particles.frag"
            "t_shader", ss + "string_text.vert", ss + "string_text.frag"
        ]

        GL.ClearColor(0.2f, 0.2f, 0.2f, 1.0f)
        GL.Enable(EnableCap.DepthTest)
        GL.Enable(EnableCap.ProgramPointSize)
        GL.Enable(EnableCap.Blend)
        GL.BlendEquation(BlendEquationMode.FuncAdd)

        // Required for Skia's premultiplied-alpha pixels
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha)

        SE_UI.Shared.OnLoad(wnd) |> ignore

        printfn "resouces initialization load"


    let keybinds (q:Entities) =
        let wnd = SE_Window.Shared

        if wnd.Pressed Keys.Escape then
            wnd.Close()
            Systems.quit()

        if wnd.Pressed Keys.P then
            Systems.unpause()
            update_bool <- true
            wnd.IsRecording <- true

        let mesh = Components.get<Enable>().Entries
        for i in 0..mesh.Length-1 do
            mesh[i] <- if wnd.Pressed (enum<Keys> (i + (int Keys.D1))) then not mesh[i] else mesh[i]

        wireframe_on <- if wnd.Pressed Keys.W then not wireframe_on else wireframe_on
        if wireframe_on then GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line)
        if not wireframe_on then GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill)
    
        wnd.KeysCache()
        

    let render_ui (q:Entities) =
        let wnd = SE_Window.Shared
        wnd.Update (fun _ -> GL.Clear(ClearBufferMask.ColorBufferBit ||| ClearBufferMask.DepthBufferBit))
        SE_UI.Shared.OnRenderFrame(SE_Window.Shared)
        

    let swap_buffers (q:Entities) =
        let wnd = SE_Window.Shared
        wnd.Update (wnd.Context.SwapBuffers)        
        

    let release_resources (q:Entities) =
        for vb in Components.get<VertexBuffer>().Entries do
            VertexBuffer.delete vb        
        
        for mesh in Components.get<Mesh>().Entries do
            mesh.Dispose()
        
        for texture in Components.get<Texture>().Entries do
            Texture.delete texture

        Shaders.unload()
        SE_Window.Shared.Dispose()
        SE_UI.Shared.OnClosed()
        for pair in colorbars do
            pair.Value.Dispose()


    let redraw_bodies (q:Entities) =
        let mesh = Components.get<Mesh>()
        let vbuf = Components.get<VertexBuffer>()
        let enabled = Components.get<Enable>()    

        for e in q do
            if Entity.has<UpdateColors> e && enabled[e] then
                VertexBuffer.update vbuf[e] mesh[e]        
                e |> Entity.remove<UpdateColors> |> ignore        
                

    let redraw_points (q:Entities) =
        let mesh = Components.get<Mesh>()
        let vbuf = Components.get<VertexBuffer>()
        let enabled = Components.get<Enable>()    

        for e in q do
            if Entity.has<UpdateColors> e && enabled[e] then
                VertexBuffer.update_sliced vbuf[e] (Entity.get<int> e) mesh[e]        
                e |> Entity.remove<UpdateColors> |> ignore        

    
    let redraw_textures (q:Entities) =
        let t = Components.get<Texture>()
        let shader = Shaders.get("t_shader")

        for e in q do
            if Entity.has<UpdateColors> e then
                colorbars[get<Colormap> e].Update t[e]
                e |> Entity.remove<UpdateColors> |> ignore        
        
    
    let render_textures (q:Entities) =
        let t = Components.get<Texture>()
        let shader = Shaders.get("t_shader")

        for e in q do
            Texture.draw t[e] shader

        
    let render_bodies (q:Entities) = 
        let m = Components.get<Mesh>()
        let t = Components.get<Matrix4>()
        let v = Components.get<VertexBuffer>()

        let camera = SE_Window.Shared.Camera
        let shader = Shaders.get("s_shader")
        let enable = Components.get<Enable>()

        shader.Use()
        shader.SetMatrix4("view", camera.GetViewMatrix())
        shader.SetMatrix4("projection", camera.GetProjectionMatrix())

        for e in q do
            if enable[e] then
                shader.SetMatrix4("model", t[e])
                VertexBuffer.draw v[e] m[e]


    let render_points (q:Entities) =
        let m = Components.get<Mesh>()
        let t = Components.get<Matrix4>()
        let v = Components.get<VertexBuffer>()

        let camera = SE_Window.Shared.Camera
        let shader = Shaders.get("p_shader")
        let enable = Components.get<bool>()

        shader.Use()
        shader.SetMatrix4("view", camera.GetViewMatrix())
        shader.SetMatrix4("projection", camera.GetProjectionMatrix())

        for e in q do
            if enable[e] then
                shader.SetMatrix4("model", t[e])
                VertexBuffer.draw_sliced v[e] (Entity.get<int> e) m[e]
        
