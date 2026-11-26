#r "../bin/Debug/net10.0/SE-renderer.dll"
#r "../bin/Debug/net10.0/SE-core.dll"
#r "../bin/Debug/net10.0/SE-data.dll"
#r "nuget: OpenTK, 4.9.4"
#r "nuget: SkiaSharp, 2.88.6"
#r "nuget: ImGui.NET, 1.91.6.1"
#r "nuget: FFMPegCore, 5.4.0"
#load "electrolysis_ecs.fsx"

open SE
open SE.Core
open SE.ECS
open SE.Spatial
open SE.Spatial.OctreeFlatten
open SE.Renderer
open SE.Plotting
open ElectrolysisEcs
open System.IO
open ImGuiNET
open OpenTK.Graphics.OpenGL4
open OpenTK.Mathematics
open OpenTK.Windowing.Common
open OpenTK.Windowing.GraphicsLibraryFramework

type IPoints = struct end
type IBody = struct end
type ITree = struct end
type UpdateColors = struct end
[<Struct>]
type StepCount = { Value: int }

let resources = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "../../../resources"))
let scale = 4.f
let jet = new Colorbar(Colormap.Jet, 0.0, 0.2)
let labels = [| "electrolyte"; "anode"; "cathode" |]
let mutable wireframe = false

let recolor (tree: Octree<Entity>) (mesh: Mesh) =
    let phis = Components.get<Phi>()
    let mutable phiMin = infinity
    tree.Iter (fun t i -> phiMin <- min phiMin phis[t[i].value].P)
    let vertices = mesh.vertices.AsSpan()
    let mutable index = 0
    for node in tree.Nodes do
        if node.flag = Flag.Leaf then
            let cell = Entity.get<Cell> node.value
            let color = jet[1000.0 * (phis[node.value].P - phiMin)]
            let p = 7*index
            vertices[p] <- float32 cell.X
            vertices[p+1] <- float32 cell.Y
            vertices[p+2] <- float32 cell.Z
            vertices[p+3] <- color.X
            vertices[p+4] <- color.Y
            vertices[p+5] <- color.Z
            vertices[p+6] <- color.W
            index <- index+1

SE_UI.Shared.OnRender (fun _ ->
    ImGui.SetNextWindowPos(System.Numerics.Vector2.Zero)
    ImGui.SetNextWindowSize(System.Numerics.Vector2(320.f, 220.f))
    ImGui.Begin("Electrolysis") |> ignore
    let e = singleton labels[0]
    let sim = Entity.get<Simulation> e
    let count = Entity.get<StepCount> e
    ImGui.Text(sprintf "Time: %.3f s  Step: %d" sim.Time count.Value)
    ImGui.Text(sprintf "Anode: %.3f uA" (1e6*sim.AnodeCurrent))
    ImGui.Text(sprintf "Cathode: %.3f uA" (1e6*sim.CathodeCurrent))
    ImGui.Text("Color: electrolyte potential above min (mV)")
    let enabled = Components.get<bool>()
    for label in labels do
        let e = singleton label
        let mutable value = enabled[e]
        if ImGui.Checkbox(label, &value) then enabled[e] <- value
    ImGui.End())

system OnLoad [] (fun _ ->
    let wnd = SE_Window.Shared
    wnd.Camera.Speed <- 0.1f
    wnd.CursorState <- CursorState.Grabbed
    wnd.Load()
    let shader name suffix = Path.Combine(resources, "shaders", name + suffix)
    Shaders.load [
        "s_shader", shader "shader" ".vert", shader "solid" ".frag"
        "p_shader", shader "particles" ".vert", shader "particles" ".frag"
        "t_shader", shader "string_text" ".vert", shader "string_text" ".frag"
    ]
    GL.ClearColor(0.2f, 0.2f, 0.2f, 1.f)
    GL.Enable(EnableCap.DepthTest)
    GL.Enable(EnableCap.ProgramPointSize)
    GL.Enable(EnableCap.Blend)
    GL.BlendEquation(BlendEquationMode.FuncAdd)
    GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha)
    SE_UI.Shared.OnLoad(wnd) |> ignore

    use gltf = new GLTF.Deserializer(Path.Combine(resources, "models/cylinder_cellFCStd.gltf"))
    let meshes = gltf.ReadMeshesParallel()
    use electrolyte = meshes[0]
    let lo, hi = RGeometry.meshes_bounds [| electrolyte |]
    let anode = { SolidV = 1.6; EquilibriumV = 0.42; ExchangeCurrent = 1e-2 }
    let cathode = { SolidV = 0.0; EquilibriumV = -0.81; ExchangeCurrent = 1e-4 }
    let tree, sim = create (float lo.X, float lo.Y, float lo.Z) (float hi.X, float hi.Y, float hi.Z) anode cathode
    initialize sim
    let points = Mesh.points (7 * tree.GetCount())
    recolor tree points

    let visual label vertexType mesh =
        singleton label
        |> set (Matrix4.CreateScale scale)
        |> set mesh
        |> set (VertexBuffer.create vertexType mesh)
        |> set true
    visual labels[0] VT2 points
    |> set (IPoints()) |> set (ITree()) |> Entity.addRef tree |> set sim |> set { StepCount.Value = 0 } |> ignore
    visual labels[1] VT1 meshes[1] |> set (IBody()) |> ignore
    visual labels[2] VT1 meshes[2] |> set (IBody()) |> ignore
    entity() |> set (jet.AsTexture(0.8f, 0.0f, 120.f, 460.f)) |> ignore
    let center = (lo + hi) / 2.f
    wnd.Camera.Position <- Vector3(center.X, center.Y, center.Z) * scale)

system OnValidate [] (fun _ ->
    let wnd = SE_Window.Shared
    if wnd.Pressed Keys.Escape then
        wnd.Close()
        Systems.quit()
    if wnd.Pressed Keys.P then
        Systems.unpause()
        wnd.IsRecording <- true
    let enabled = Components.get<bool>()
    for i, key in [| 0, Keys.D1; 1, Keys.D2; 2, Keys.D3 |] do
        let e = singleton labels[i]
        if wnd.Pressed key then enabled[e] <- not enabled[e]
    if wnd.Pressed Keys.W then
        wireframe <- not wireframe
        GL.PolygonMode(TriangleFace.FrontAndBack, if wireframe then PolygonMode.Line else PolygonMode.Fill)
    wnd.KeysCache())

system OnUpdate [typeof<Simulation>; typeof<StepCount>; typeof<ITree>] (fun q ->
    let simulations = Components.get<Simulation>()
    let steps = Components.get<StepCount>()
    for e in q do
        if steps[e].Value < 100 then
            step simulations[e] 1.0
            steps[e] <- { Value = steps[e].Value+1 }
            recolor (Entity.getRef<Octree<Entity>> e) (Entity.get<Mesh> e)
            e |> Entity.add<UpdateColors> |> ignore
        else Systems.quit())

system PreRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IPoints>; typeof<ITree>] (fun q ->
    for e in q do
        if Entity.has<UpdateColors> e then
            let tree = Entity.getRef<Octree<Entity>> e
            VertexBuffer.update_sliced (Entity.get<VertexBuffer> e) (tree.GetCount()) (Entity.get<Mesh> e)
            if Entity.get<bool> e then VideoCapture.frame SE_Window.Shared
            e |> Entity.remove<UpdateColors> |> ignore)

system OnRender [] (fun _ ->
    let wnd = SE_Window.Shared
    wnd.Update (fun _ -> GL.Clear(ClearBufferMask.ColorBufferBit ||| ClearBufferMask.DepthBufferBit))
    SE_UI.Shared.OnRenderFrame(wnd))

system OnRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IBody>] (fun q ->
    let wnd = SE_Window.Shared
    let shader = Shaders.get("s_shader")
    shader.Use()
    shader.SetMatrix4("view", wnd.Camera.GetViewMatrix())
    shader.SetMatrix4("projection", wnd.Camera.GetProjectionMatrix())
    for e in q do
        if Entity.get<bool> e then
            shader.SetMatrix4("model", Entity.get<Matrix4> e)
            VertexBuffer.draw (Entity.get<VertexBuffer> e) (Entity.get<Mesh> e))

system OnRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IPoints>; typeof<ITree>] (fun q ->
    let wnd = SE_Window.Shared
    let shader = Shaders.get("p_shader")
    shader.Use()
    shader.SetMatrix4("view", wnd.Camera.GetViewMatrix())
    shader.SetMatrix4("projection", wnd.Camera.GetProjectionMatrix())
    for e in q do
        if Entity.get<bool> e then
            shader.SetMatrix4("model", Entity.get<Matrix4> e)
            let tree = Entity.getRef<Octree<Entity>> e
            VertexBuffer.draw_sliced (Entity.get<VertexBuffer> e) (tree.GetCount()) (Entity.get<Mesh> e))

system OnRender [typeof<Texture>] (fun q ->
    let shader = Shaders.get("t_shader")
    for e in q do Texture.draw (Entity.get<Texture> e) shader)

system PostRender [] (fun _ ->
    let wnd = SE_Window.Shared
    wnd.Update (wnd.Context.SwapBuffers))

system OnExit [] (fun _ ->
    let sim = Entity.get<Simulation> (singleton labels[0])
    let cells = Components.get<Cell>()
    let phis = Components.get<Phi>()
    let profile =
        sim.Cells
        |> Array.map (fun e ->
            let c = cells[e]
            (c.X*c.X + c.Z*c.Z, c.Y), phis[e].P)
        |> Array.sortBy fst
        |> Array.groupBy (fun ((_,y),_) -> y)
        |> Array.sortBy fst
        |> Array.map (fun (_, cells) -> snd cells[0])
    Gnuplot()
    |> Gnuplot.datablockX profile "potential"
    |>> "set term pngcairo size 800,600"
    |>> "set out 'plot.png'"
    |>> "set xlabel 'Axial cell index (cathode to anode)'"
    |>> "set ylabel 'Electrolyte potential (V)'"
    |>> "plot $potential with lines"
    |> Gnuplot.run |> ignore
    for vb in Components.get<VertexBuffer>().Entries do VertexBuffer.delete vb
    for mesh in Components.get<Mesh>().Entries do mesh.Dispose()
    for texture in Components.get<Texture>().Entries do Texture.delete texture
    Shaders.unload()
    SE_UI.Shared.OnClosed()
    SE_Window.Shared.Dispose()
    jet.Dispose())

Systems.progress ()

