#r "../bin/Debug/net10.0/SE-renderer.dll"
#r "../bin/Debug/net10.0/SE-core.dll"
// #r "../bin/Debug/net10.0/SE-data.dll"
#r "../bin/Release/net10.0/SE-renderer.dll"
#r "../bin/Release/net10.0/SE-core.dll"
#r "nuget: OpenTK, 4.9.4"
#r "nuget: SkiaSharp, 2.88.6"
#r "nuget: ImGui.NET, 1.91.6.1"
#r "nuget: FFMPegCore, 5.4.0"

open SE
open SE.Core
open SE.ECS
open SE.Spatial
open SE.Renderer
open SE.Plotting
open System
open System.Runtime.InteropServices
open System.Runtime.CompilerServices
open FSharp.NativeInterop
open OctreeFlatten

open FSharp.Data.UnitSystems.SI.UnitSymbols

open SkiaSharp
open ImGuiNET
open FFMpegCore
open FFMpegCore.Pipes

open OpenTK.Core
open OpenTK.Graphics
open OpenTK.Graphics.OpenGL4
open OpenTK.Mathematics
open OpenTK.Windowing.Common
open OpenTK.Windowing.Common.Input
open OpenTK.Windowing.Desktop
open OpenTK.Windowing.GraphicsLibraryFramework

type [<Struct>] Temperature = {T:double<K>}
type [<Struct>] Velocity = {u:Vector3}

type [<Measure>] L  

type [<Struct>] Phi = {p:double<V>}
type [<Struct>] H2 = {M:double<mol/L>}
type [<Struct>] O2 = {M:double<mol/L>}
type [<Struct>] OH = {M:double<mol/L>}
type [<Struct>] Na = {M:double<mol/L>}
// type [<Struct>] I = {i:double<A/m^2>}
// type [<Struct>] Ik = {ik:double<C m/L s>}
// type [<Struct>] NH2 = {n: double<m mol/L s>}
// type [<Struct>] NO2 = {n: double<m mol/L s>}
// type [<Struct>] NOH = {n: double<m mol/L s>}
// type [<Struct>] NNa = {n: double<m mol/L s>}

let faraday = 96485.0
let thermalV = 8.31446261815324 * 298.0 / faraday
let private charge = [| 0.0; 0.0; -1.0; 1.0 |]
let private diffusivity = [| 4.5e-9; 2.0e-9; 5.3e-9; 1.33e-9 |]

[<Struct>]
type StepCount = { Value: int }

[<Struct>]
type Surface = | Anode | Cathode

[<Struct>]
type Electrode = { SolidV: float; EquilibriumV: float; ExchangeCurrent: float }

[<Struct>]
type Face = { P: Entity; Q: Entity; Area: float; Distance: float }

[<Struct>]
type Boundary = { Cell: Entity; Area: float; Surface: Surface; Electrode: Electrode }

[<Struct>]
type Simulation =
    val mutable Time: float
    val mutable AnodeCurrent: float
    val mutable CathodeCurrent: float
    val mutable Volume: float

    new(time, anode, cathode, volume) = {
        Time = time
        AnodeCurrent = anode
        CathodeCurrent = cathode
        Volume = volume
    }

    member this.Faces = Components.get<Face>().Entities
    member this.Boundaries = Components.get<Boundary>().Entities
    
    // { Cells: Entity[]; Faces: Entity[]; Boundaries: Entity[]; Volume: float

type UpdateColors = struct end
type ITree = struct end
type IPoints = struct end
type IBody = struct end

let [<Literal>] N = 100
let [<Literal>] L = 10
let [<Literal>] k = 2
let [<Literal>] ss = "../../../resources/shaders/"

// let [<Literal>] Φs_a = 0.5<V>  // ANODE
// let [<Literal>] i0_a = 1e-2<A/m^2>
// let [<Literal>] a_anode = 0.5

// let [<Literal>] Phi_s_cathode = 0.0<V>  // ANODE
// let [<Literal>] i0_cathode = 1e-4<A/m^2>
// let [<Literal>] a_cathode = 0.5
// let [<Literal>] kappa = 0.5<S/m>

// let [<Literal>] C_O2 = 0.0<mol/L>
// let [<Literal>] C_H2 = 0.0<mol/L>
// let [<Literal>] C_OH = 0.5<mol/L>
// let [<Literal>] C_Na = 0.5<mol/L>
// let [<Literal>] F = 96485.0<C/mol>
// let [<Literal>] R = 8.31446261815324<J K^-1 mol^-1>
// let [<Literal>] T = 298.0<K>

let path =
    "../../../resources/models/cylinder_cellFCStd.gltf"

let scale =
    match path with
    | GLTF.IsTxt -> 0.2f
    | GLTF.IsPly -> 10.f
    | GLTF.IsGltf -> 4.f
    | _ -> 1.f
      
let colorbars = Map[
    Colormap.Jet, new Colorbar(Colormap.Jet, 0., 0.5)
    Colormap.Gray, new Colorbar(Colormap.Gray, 0., 0.5)
]

// mutable global variables
let mutable update_count = 0
let mutable update_bool = true
let mutable wireframe_on = false

let inline vec3 (v:Vector3) = System.Numerics.Vector3(v.X, v.Y, v.Z)

// rendering trait
let solid = prefab3 (IBody()) UpdateColors (Matrix4.CreateScale scale)
let fluid = prefab3 (IPoints()) UpdateColors (Matrix4.CreateScale scale)
let visual VT mesh e = e |> set (VertexBuffer.create VT mesh) |> set mesh |> set true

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
        // printfn "vertices: %d, nodes: %d" (vertices.Length/7) (nodes.Length)
        let mutable i = 0
        for u in nodes do
            if u.flag = Flag.Leaf then
                let p = u.Center
                let c = colorbar[conv T[u.value]]
                // vertices[i*L + 0] <- p.X
                // vertices[i*L + 1] <- p.Y
                // vertices[i*L + 2] <- p.Z
                vertices[i*L + 3] <- c.X
                vertices[i*L + 4] <- c.Y
                vertices[i*L + 5] <- c.Z
                vertices[i*L + 6] <- c.W
                i <- i + 1        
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

            // vertices[i*L + 1] <- p.Y
            // vertices[i*L + 0] <- p.X
            // vertices[i*L + 2] <- p.Z
            // vertices[i*L + 3] <- n.X
            // vertices[i*L + 4] <- n.Y
            // vertices[i*L + 5] <- n.Z
            vertices[i*L + 6] <- c.X
            vertices[i*L + 7] <- c.Y
            vertices[i*L + 8] <- c.Z
            vertices[i*L + 9] <- c.W
    | _ ->
        failwith "Not valid mesh.L value"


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

// load resources
system OnLoad [] (fun _ ->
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
)

// controls
system OnValidate [] (fun _ ->
    let wnd = SE_Window.Shared

    if wnd.Pressed Keys.Escape then
        wnd.Close()
        Systems.quit()

    if wnd.Pressed Keys.P then
        Systems.unpause()
        update_bool <- true
        wnd.IsRecording <- true

    let mesh = Components.get<bool>().Entries
    for i in 0..mesh.Length-1 do
        mesh[i] <- if wnd.Pressed (enum<Keys>(int(Keys.D1) + i)) then not mesh[i] else mesh[i]
    // mesh[0] <- if wnd.Pressed Keys.D1 then not mesh[0] else mesh[0]
    // mesh[1] <- if wnd.Pressed Keys.D2 then not mesh[1] else mesh[1]
    // mesh[2] <- if wnd.Pressed Keys.D3 then not mesh[2] else mesh[2]

    wireframe_on <- if wnd.Pressed Keys.W then not wireframe_on else wireframe_on
    if wireframe_on then GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line)
    if not wireframe_on then GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill)
    
    wnd.KeysCache()
)

// clear all resources
system OnExit [] (fun _ ->
    while not update_bool do
        Threading.Thread.SpinWait(100)
    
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
        
    // VideoCapture.export ".gif" SE_Window.Shared
)

system PreRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<bool>] (fun q ->
    let mesh = Components.get<Mesh>()
    let vbuf = Components.get<VertexBuffer>()
    let enabled = Components.get<bool>()    

    for e in q do
        if Entity.has<UpdateColors> e && enabled[e] then
            // VideoCapture.frame SE_Window.Shared

            if Entity.has<IBody> e then
                VertexBuffer.update vbuf[e] mesh[e]        
                Entity.remove<UpdateColors> e |> ignore        

            elif Entity.has<IPoints> e then
                VertexBuffer.update_sliced vbuf[e] (Entity.get<int> e) mesh[e]        
                Entity.remove<UpdateColors> e |> ignore        
)

system OnRender [] (fun _ ->
    let wnd = SE_Window.Shared
    wnd.Update (fun _ -> GL.Clear(ClearBufferMask.ColorBufferBit ||| ClearBufferMask.DepthBufferBit))
    SE_UI.Shared.OnRenderFrame(wnd)
)

system OnRender [typeof<Texture>] (fun q ->
    let t = Components.get<Texture>()
    let shader = Shaders.get("t_shader")

    for e in q do
        Texture.draw t[e] shader
)

// render solid volumes
system OnRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IBody>] (fun q ->
    let camera = SE_Window.Shared.Camera
    let shader = Shaders.get("s_shader")

    shader.Use()
    shader.SetMatrix4("view", camera.GetViewMatrix())
    shader.SetMatrix4("projection", camera.GetProjectionMatrix())

    for e in q do
        if Entity.get<bool> e then
            shader.SetMatrix4("model", Entity.get<Matrix4> e)
            VertexBuffer.draw (Entity.get<VertexBuffer> e) (Entity.get<Mesh> e)
)

// render points
system OnRender [typeof<Mesh>; typeof<VertexBuffer>; typeof<IPoints>] (fun q ->
    let camera = SE_Window.Shared.Camera
    let shader = Shaders.get("p_shader")

    shader.Use()
    shader.SetMatrix4("view", camera.GetViewMatrix())
    shader.SetMatrix4("projection", camera.GetProjectionMatrix())

    for e in q do
        if Entity.get<bool> e then
            shader.SetMatrix4("model", Entity.get<Matrix4> e)
            VertexBuffer.draw_sliced (Entity.get<VertexBuffer> e) (Entity.get<int> e) (Entity.get<Mesh> e)
)

system PostRender [] (fun _ ->
    let wnd = SE_Window.Shared
    wnd.Update (wnd.Context.SwapBuffers)        
)


system OnLoad [] (fun _ ->
    let meshes =
        use gltf = new GLTF.Deserializer(path)
        gltf.ReadMeshesParallel()
    
    let (v_min,v_max) =
        meshes
        |> RGeometry.meshes_bounds
    
    let tree = 
        meshes[0]
        |> ofMesh<Entity> N k
        
    printfn "v_min: %A" v_min
    printfn "v_max: %A" v_max
    let t_count = tree.GetCount()

    singleton "electrolyte"
    |> fluid |> visual VT2 (Mesh.points(t_count)) |> set tree |> set t_count |> set Colormap.Jet
    |> ignore
        
    singleton "anode"
    |> solid |> visual VT1 meshes[1] |> set Colormap.Gray
    |> ignore
        
    singleton "cathode"
    |> solid |> visual VT1 meshes[2] |> set Colormap.Gray
    |> ignore

    entity() |> set (colorbars[Colormap.Jet].AsTexture(0.8f, 0.0f, 120.f, 460.f)) |> ignore
    entity() |> set (colorbars[Colormap.Gray].AsTexture(0.8f, -0.8f, 120.f, 460.f)) |> ignore    

    let p = tree.Root.Center    
    let wnd = SE_Window.Shared
    wnd.Camera.Position <- Vector3(p.X, p.Y, p.Z)
    wnd.Camera.Speed <- wnd.Camera.Speed * 0.1f
)


let initialize (sim: Simulation) =
    let cells = Components.get<Cell>()
    let phis = Components.get<Phi>()
    let faceComponents = Components.get<Face>()
    let boundaryComponents = Components.get<Boundary>()
    // let faces = sim.Faces |> Array.map (fun e ->
    //     let f = faceComponents[e]
    //     { FaceData.P = cells[f.P].Index; Q = cells[f.Q].Index; Area = f.Area; Distance = f.Distance })
    // let boundaries = sim.Boundaries |> Array.map (fun e ->
    //     let b = boundaryComponents[e]
    //     { BoundaryData.Cell = cells[b.Cell].Index; Area = b.Area; Surface = b.Surface; Electrode = b.Electrode })
    let c = Array.init sim.Cells.Length (fun _ -> [| 0.0; 0.0; 500.0; 500.0 |])
    let phi, currents = solvePotential faces boundaries c (sim.Cells |> Array.map (fun e -> phis[e].P))
    fluxes faces boundaries c phi currents |> ignore
    for i in 0 .. sim.Cells.Length-1 do phis[sim.Cells[i]] <- { P = phi[i] }
    sim.AnodeCurrent <- boundaries |> Array.mapi (fun i b -> if b.Surface = Anode then currents[i] else 0.0) |> Array.sum
    sim.CathodeCurrent <- boundaries |> Array.mapi (fun i b -> if b.Surface = Cathode then currents[i] else 0.0) |> Array.sum


let private dot (x: float[]) (y: float[]) =
    let mutable sum = 0.0
    for i in 0 .. x.Length-1 do sum <- sum + x[i]*y[i]
    sum

let private maxAbs (a: float[]) =
    let mutable norm = 0.0
    for x in a do norm <- max norm (if Double.IsFinite x then abs x else infinity)
    norm

let private boundaryCurrent (c:Components<OH>) (phi:Components<Phi>) (E:Electrode) e =
    let eq = E.EquilibriumV - thermalV * log (c[e].M / 500.0<mol/L>)
    let eta = E.SolidV - eq - (double phi[e].p)
    let x = if abs eta < 1e-14 then 0.0 else eta / (2.0 * thermalV)
    2.0 * E.ExchangeCurrent * sinh x, E.ExchangeCurrent / thermalV * cosh x


let private solvePotential (initial: float[]) =
    let faces = Components.get<Face>()
    let boundary = Components.get<Boundary>()
    let phi = Components.get<Phi>()
    let c0 = Components.get<H2>()
    let c1 = Components.get<O2>()
    let c2 = Components.get<OH>()
    let c2 = Components.get<Na>()
    let c = [|c0; c1; c2; c3|]
    
    let diff, conductance =
        for e in faces.Entities do
            let f = faces[e]
            let rate s = diffusivity[s] * f.Area / f.Distance
            // let d s = rate s * (c[f.P][s] - c[f.Q][s])
            // let g s = rate s * (c[f.P][s] + c[f.Q][s]) / 2.0
            // faraday * (d 3 - d 2), faraday / thermalV * (g 3 + g 2)) |> Array.unzip
    // let boundarySlope = Array.zeroCreate c.Length
    // let rates = Array.zeroCreate boundaries.Length
    // let residual (phi: float[]) =
    //     let r = Array.zeroCreate c.Length
    //     Array.Clear boundarySlope
    //     for i in 0 .. faces.Length-1 do
    //         let f = faces[i]
    //         let current = diff[i] + conductance[i] * (phi[f.P] - phi[f.Q])
    //         r[f.P] <- r[f.P] + current
    //         r[f.Q] <- r[f.Q] - current
    //     for i in 0 .. boundaries.Length-1 do
    //         let b = boundaries[i]
    //         let j, slope = boundaryCurrent c phi b
    //         rates[i] <- b.Area*j
    //         r[b.Cell] <- r[b.Cell] - rates[i]
    //         boundarySlope[b.Cell] <- boundarySlope[b.Cell] + b.Area*slope
    //     r
    // let linearStep (r: float[]) tolerance =
    //     let diagonal = Array.copy boundarySlope
    //     for i in 0 .. faces.Length-1 do
    //         let f = faces[i]
    //         diagonal[f.P] <- diagonal[f.P] + conductance[i]
    //         diagonal[f.Q] <- diagonal[f.Q] + conductance[i]
    //     let x = Array.zeroCreate c.Length
    //     let v = Array.zeroCreate c.Length
    //     let rem = Array.map (~-) r
    //     let z = Array.mapi (fun p a -> a/diagonal[p]) rem
    //     let d = Array.copy z
    //     let mutable rz = dot rem z
    //     let mutable iter = 0
    //     while maxAbs rem > tolerance && iter < 2000 do
    //         for p in 0 .. v.Length-1 do v[p] <- boundarySlope[p]*d[p]
    //         for i in 0 .. faces.Length-1 do
    //             let f = faces[i]
    //             let j = conductance[i]*(d[f.P]-d[f.Q])
    //             v[f.P] <- v[f.P]+j
    //             v[f.Q] <- v[f.Q]-j
    //         let alpha = rz / dot d v
    //         for p in 0 .. x.Length-1 do
    //             x[p] <- x[p]+alpha*d[p]
    //             rem[p] <- rem[p]-alpha*v[p]
    //             z[p] <- rem[p]/diagonal[p]
    //         let nextRz = dot rem z
    //         let beta = nextRz/rz
    //         for p in 0 .. x.Length-1 do d[p] <- z[p]+beta*d[p]
    //         rz <- nextRz
    //         iter <- iter+1
    //     if not (maxAbs rem <= tolerance) then failwith "Electrolyte potential: linear solve did not converge."
    //     x
    
    let tolerance = 1e-8 * (boundaries |> Array.minBy _.Area).Area
    let mutable phi = initial
    let mutable r = residual phi
    let mutable iter = 0
    while maxAbs r > tolerance && iter < 40 do
        let delta = linearStep r (max (0.1*tolerance) (0.01*maxAbs r))
        let mutable scale = 1.0
        let candidate () = Array.map2 (fun p d -> p+scale*d) phi delta
        let mutable nextPhi = candidate()
        let mutable nextR = residual nextPhi
        while not (maxAbs nextR < maxAbs r) && scale > 1e-6 do
            scale <- scale/2.0
            nextPhi <- candidate()
            nextR <- residual nextPhi
        if not (maxAbs nextR < maxAbs r) then
            failwith "Electrolyte potential: Newton step did not reduce the current residual."
        phi <- nextPhi
        r <- nextR
        iter <- iter+1
    if not (maxAbs r <= tolerance) then failwith "Electrolyte potential: charge balance did not converge."
    phi, rates
    
let private fluxes (currents: float[]) =
    let faces = Components.get<Face>()
    let boundary = Components.get<Boundary>()
    let phi = Components.get<Phi>()
    let c0 = Components.get<H2>()
    let c1 = Components.get<O2>()
    let c2 = Components.get<OH>()
    let c2 = Components.get<Na>()

    let interior =
        faces |> Array.map (fun f ->
            Array.init 4 (fun s ->
                let psi = charge[s]*(phi[f.Q]-phi[f.P])/thermalV
                if abs psi > 2.0 then failwith "Migration exceeds the centered flux limit; refine the transport grid."
                f.Area*diffusivity[s]/f.Distance *
                    ((1.0-psi/2.0)*c[f.P][s] - (1.0+psi/2.0)*c[f.Q][s])))
    let boundary =
        boundaries |> Array.mapi (fun i b ->
            let j = currents[i]/faraday
            match b.Surface with
            | Anode -> [| 0.0; -j/4.0; j; 0.0 |]
            | Cathode -> [| j/2.0; 0.0; j; 0.0 |])
    interior, boundary

// guess potential and concetrations
system PostLoad [] (fun _ ->
    let e0 = singleton "electrolyte"
    let t0 = Entity.get<Octree<Entity>> e0
    let bits = t0.Stencil
    let v_min = t0.Vmin
    let v_max = t0.Vmax

    printfn "count: %d, internal: %d, boundary: %d, total: %d" (t0.GetCount()) (t0.GetInternalCount()) (t0.GetBoundaryCount()) (t0.GetTotalCount())

    // for i in 0..k do
    //     for j in 0..N-1 do
    //         for l in 0..N-1 do
    //             if bits[i*N*N + j*N + l] then
    //                 let p = GridGeneration3D.to_cartesian_system i j l N v_min v_max
    //                 let ni = t0.Traverse(p)
    //                 for _ in 1..k do t0.Dense(ni)
    // for i=N-1 downto N-k-1 do
    //     for j in 0..N-1 do
    //         for l in 0..N-1 do
    //             if bits[i*N*N + j*N + l] then
    //                 let p = GridGeneration3D.to_cartesian_system i j l N v_min v_max
    //                 let ni = t0.Traverse(p)
    //                 for _ in 1..k do t0.Dense(ni)
    // t0.AssignFlags()
                    
    printfn "count: %d, internal: %d, boundary: %d, total: %d" (t0.GetCount()) (t0.GetInternalCount()) (t0.GetBoundaryCount()) (t0.GetTotalCount())
    e0
    |> set (t0.GetCount())
    |> ignore
    
    let anode = { SolidV = 1.6; EquilibriumV = 0.42; ExchangeCurrent = 1e-2 }
    let cathode = { SolidV = 0.0; EquilibriumV = -0.81; ExchangeCurrent = 1e-4 }
    let phi0 = ((anode.SolidV - anode.EquilibriumV) + (cathode.SolidV - cathode.EquilibriumV)) / 2.0
    t0.Iter (fun t ni ->
        t[ni].value <-
            entity()
            |> set {Phi.p = phi0*1.<V>}
            |> set {H2.M = 0.0<mol/L>}
            |> set {O2.M = 0.0<mol/L>}
            |> set {OH.M = 0.5<mol/L>}
            |> set {Na.M = 0.5<mol/L>}
    )
    
    let addFace p q area distance =
        entity() |> set { Face.P = p; Q = q; Area = area; Distance = distance } |> ignore
        
    let addBoundary e area surface electrode =
        entity() |> set { Boundary.Cell = e; Area = area; Surface = surface; Electrode = electrode } |> ignore

    // let cells = Components.get<>
    t0.Iter (fun t ni ->
        let e = t[ni].value
        let c = t[ni].Center
        let I,J,K = GridGeneration3D.to_stencil_system N c t0.Vmin t0.Vmax 
        let neighbor x y z area distance =
            let p = Numerics.Vector3(float32 x, float32 y, float32 z)
            let ni = t0.Traverse p
            if ni >= 0 && t0[ni].flag = Flag.Leaf then
                let q = t0[ni].value
                if q = 0u then failwith "Octree leaf has no cell entity."
                addFace q e (double area) (double distance)
        let dx = t0.dX
        let dy = t0.dY
        let dz = t0.dZ
        if I > 0 then neighbor (c.X-dx) c.Y c.Z (dy*dz) dx
        if J > 0 then neighbor c.X (c.Y-dy) c.Z (dx*dz) dy
        if K > 0 then neighbor c.X c.Y (c.Z-dz) (dx*dy) dz
        if J = 0 then addBoundary e (double (dx*dz)) Cathode cathode
        if J = N-1 then addBoundary e (double (dx*dz)) Anode anode
    )
    
    let dx = t0.dX
    let dy = t0.dY
    let dz = t0.dZ
    singleton "sim" |> set (Simulation(0.0, 0.0, 0.0, double(dx*dy*dz))) |> ignore

    recolor<Phi> (fun p -> double p.p) e0
    VertexBuffer.update (Entity.get<VertexBuffer> e0) (Entity.get<Mesh> e0)          
)

system PostLoad [] (fun _ ->
    printfn "count: %d" (Components.get<Phi>().Count)
    printfn "count: %d" (Components.get<H2>().Count)
    
    let e0 = singleton "electrolyte"
    let e1 = singleton "anode"
    let e2 = singleton "cathode"
    // let t0 = mref e0
    let t0 = Entity.get<Octree<Entity>> e0
    printfn "count: %d, internal: %d, boundary: %d, total: %d" (t0.GetCount()) (t0.GetInternalCount()) (t0.GetBoundaryCount()) (t0.GetTotalCount())

    // mesh_names.Add(sprintf "body_%d: %d/ %d" 0 (t0.GetInternalCount()) (t0.GetCount()))
    // mesh_names.Add(sprintf "body_%d:" 1)
    // mesh_names.Add(sprintf "body_%d:" 2)
    e0 |> set (sprintf "body_%d: %d/ %d" 0 (t0.GetInternalCount()) (t0.GetCount())) |> ignore
    e1 |> set (sprintf "body_%d:" 1) |> ignore
    e2 |> set (sprintf "body_%d:" 2) |> ignore
)

// compute the overpotential
let overpotential () =
    let e0 = singleton "electrolyte"
    // let t0 = mref e0
    let t0 = Entity.get<Octree<Entity>> e0
    let bits = t0.Stencil
    let v_min = t0.Vmin
    let v_max = t0.Vmax

    let Eeq = 0.0<V>
    let φ = Components.get<Phi>()

    let i = 0
    for j in 0..N-1 do
        for l in 0..N-1 do
            if bits[i*N*N + j*N + l] then
                let p = GridGeneration3D.to_cartesian_system i j l N v_min v_max
                let u = t0[p]

                if u.bounds = Bounds.Boundary then
                    let eta = Φs_a - φ[u.value].p - Eeq
                    let i_HER = i0_a * (exp((a_anode * F * eta)/(R * T)))
                    let N_H2 = -i_HER/(2.*F)
                    let N_OH = i_HER/F

                    u.value
                    |> set {i = i_HER}
                    |> set {p = eta}
                    |> ignore        


// evaluate the Butler-Volmer current density
let Butler_Volmer () = ()
    // let e0 = singleton "electrolyte"
    // let e1 = singleton "anode"
    // let e2 = singleton "cathode"

    // let t0 = mref e0
    // let t1 = mref e1
    // let t2 = mref e2
    
    // let Phi = Components.get<Potential>() 
    // t1.Iter (fun t i ->
    //     let u = t[i]
    //     match u.bounds with
    //     | Bounds.Boundary ->
    //         let eta = Phi[u.value].p
    //         let i_HER = i0_anode * (exp((a_anode * F * eta)/(R * T)))
    //         let v = t0.MapTo(u.Center)

    //         let N_H2 = -i_HER/(2.*F)
    //         let N_OH = i_HER/F

    //         v.value
    //         |> set {i = i_HER}
    //         |> ignore            

    //     | _ -> ()        
    // )

// Convert this current into flux boundary conditions.
system OnUpdate [] (fun _ ->
    ()
)

// Solve the Nernst-Planck transport equations.
let Nerst_Planck () =
    let e0 = singleton "electrolyte"
    // let t = mref e0
    let t = Entity.get<Octree<Entity>> e0
    let bits = t.Stencil
    let v_min = t.Vmin
    let v_max = t.Vmax
    
    let cH2 = Components.get<H2>()
    let cO2 = Components.get<O2>()
    let cOH = Components.get<OH>()
    let cNa = Components.get<Na>()
    let φ = Components.get<Phi>()


    let I = 1
    // for J in 0..N-1 do
    let options = Threading.Tasks.ParallelOptions(MaxDegreeOfParallelism = 4)
    Threading.Tasks.Parallel.For(0, N, options, fun J ->
        let nodes = t.Nodes

        for l in 0..N-1 do
            if bits[I*N*N + J*N + l] then
                let p = GridGeneration3D.to_cartesian_system I J l N v_min v_max
                let i = t.Traverse(p)
                let u = nodes[i] 
                ()

                if u.bounds = Bounds.Internal then
                    let N_H2 =
                        let D = 1.0<m^2/s>
                        let z = 1.0                
                        let diffusion = -D * (1.0<mol/L> * diff cH2 t i)
                        let migration = -((z * D * F)/(R*T)) * cH2[u.value].M * (1.0<V> * diff φ t i) 
                        let convection = cH2[u.value].M * 0.0<m/s>
                        diffusion + migration + convection

                    let N_O2 =
                        let D = 1.0<m^2/s>
                        let z = 2.0                
                        let diffusion = -D * (1.0<mol/L> * diff cO2 t i)
                        let migration = -((z * D * F)/(R*T)) * cO2[u.value].M * (1.0<V> * diff φ t i) 
                        let convection = cO2[u.value].M * 0.0<m/s>
                        diffusion + migration + convection

                    let N_OH =
                        let D = 1.0<m^2/s>
                        let z = 2.0                
                        let diffusion = -D * (1.0<mol/L> * diff cOH t i)
                        let migration = -((z * D * F)/(R*T)) * cOH[u.value].M * (1.0<V> * diff φ t i) 
                        let convection = cOH[u.value].M * 0.0<m/s>
                        diffusion + migration + convection

                    let N_Na =
                        let D = 1.0<m^2/s>
                        let z = 2.0                
                        let diffusion = -D * (1.0<mol/L> * diff cNa t i)
                        let migration = -((z * D * F)/(R*T)) * cNa[u.value].M * (1.0<V> * diff φ t i) 
                        let convection = cNa[u.value].M * 0.0<m/s>
                        diffusion + migration + convection

                    let i_e = F * (1.*N_H2 + 2.*N_O2 + 1.*N_OH + 2.*N_Na)
                    u.value
                    |> set {ik = i_e}
                    |> ignore
    )


// solve nabla i_e = 0
let solve_current_density () =
    let e0 = singleton "electrolyte"
    // let t0 = mref e0
    let t0 = Entity.get<Octree<Entity>> e0

    let ik = Components.get<Ik>()

    t0.IterParallel 4 (fun t ni ->
        match t[ni].bounds with
        | Bounds.Internal -> 
            let u  = t[ni,  0,0,0]
            let i  = t[ni, -1,0,0]
            let i' = t[ni, +1,0,0]
            let j  = t[ni, 0,-1,0]
            let j' = t[ni, 0,+1,0]
            let l  = t[ni, 0,0,-1]
            let l' = t[ni, 0,0,+1]

            let x1 = double (u.Center - i.Center).X
            let y1 = double (u.Center - j.Center).Y
            let z1 = double (u.Center - l.Center).Z

            let x2 = double (i'.Center - u.Center).X
            let y2 = double (j'.Center - u.Center).Y
            let z2 = double (l'.Center - u.Center).Z
            ()

            ik[u.value] <- { ik = 
                ((x1*x2)/(x2-x1)) * ((x2/(x1*(x1+x2)))*ik[i.value].ik - (x1/(x2*(x1+x2)))*ik[i'.value].ik) +
                ((y1*y2)/(y2-y1)) * ((y2/(y1*(y1+y2)))*ik[j.value].ik - (y1/(y2*(y1+y2)))*ik[j'.value].ik) +
                ((z1*z2)/(z2-z1)) * ((z2/(z1*(z1+z2)))*ik[l.value].ik - (z1/(z2*(z1+z2)))*ik[l'.value].ik) 
            }
            
        | Bounds.Boundary -> ()
        | _ -> ()
    )

system OnUpdate [] (fun _ ->
    if update_count > 100 then Systems.quit()

    if update_bool then
        update_bool <- false
        task_new (fun _ ->
            let e0 = singleton "electrolyte"
            let e1 = singleton "anode"
            let e2 = singleton "cathode"
            let t0 = mref e0

            try
                overpotential ()
            with
                | e -> printfn "overpotential %s" e.Message
            try
                Nerst_Planck () |> ignore
            with
                | e -> printfn "Nerst-Planck %s" e.Message
            try
                solve_current_density ()
            with
                | e -> printfn "Solve %s" e.Message

            recolor<Phi> colorbars[Entity.get<Colormap> e0] (fun v -> double v.p) e0
            let electrolyte_count = t0.GetCount()
            e0 |> Entity.add<UpdateColors> |> set electrolyte_count |> ignore

            update_bool <- true
            update_count <- update_count + 1
        ) |> ignore
)

system OnExit [] (fun _ ->
    let e0 = singleton "electrolyte"
    let e1 = singleton "anode"
    let e2 = singleton "cathode"
    // let t0 = mref e0
    let t0 = Entity.get<Octree<Entity>> e0
    let bits = t0.Stencil
    let v_min = t0.Vmin
    let v_max = t0.Vmax

    let ik = Components.get<Ik>()
    let values = ResizeArray<double>()

    let j = N/2
    let l = N/2
    for i in 0..N-1 do
        if bits[i*N*N + j*N + l] then
            let p = GridGeneration3D.to_cartesian_system i j l N v_min v_max
            let u = t0[p]
            if Entity.has<Phi> u.value then
                let v = double ik[u.value].ik
                values.Add(v)
                // printfn "ik: %g" v

    printfn "values.count: %d" (values.Count)

    Gnuplot()
    |> Gnuplot.datablockX (values.ToArray()) "points"
    |>> "set term pngcairo size 800,600"
    |>> "set out 'plot.png'"
    |>> "plot $points"
    |> Gnuplot.run
    |> ignore
)

Systems.progress ()

