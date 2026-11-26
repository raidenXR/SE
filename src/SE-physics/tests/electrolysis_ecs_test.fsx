#r "../bin/Debug/net10.0/SE-core.dll"
#load "electrolysis_ecs.fsx"

open System
open System.Collections.Generic
open SE.ECS
open SE.Spatial.OctreeFlatten
open ElectrolysisEcs

let assertNear label tolerance expected actual =
    if not (Double.IsFinite actual) || abs (actual-expected) > tolerance then
        failwithf "%s: expected %.15g, got %.15g" label expected actual

let xmin, ymin, zmin = -0.005, 0.0, -0.005
let xmax, ymax, zmax = 0.005, 0.02, 0.005
let dx, dy, dz = (xmax-xmin)/16.0, (ymax-ymin)/32.0, (zmax-zmin)/16.0
let anode = { SolidV = 1.6; EquilibriumV = 0.42; ExchangeCurrent = 1e-2 }
let cathode = { SolidV = 0.0; EquilibriumV = -0.81; ExchangeCurrent = 1e-4 }
let tree, sim = create (xmin,ymin,zmin) (xmax,ymax,zmax) anode cathode
let cells = Components.get<Cell>()
let faces = Components.get<Face>()
let boundaries = Components.get<Boundary>()
let positions = Dictionary<int*int*int, Entity>()
for e in sim.Cells do
    let c = cells[e]
    positions.Add((c.I,c.J,c.K), e)
    if tree[tree.Traverse(System.Numerics.Vector3(float32 c.X, float32 c.Y, float32 c.Z))].value <> e then
        failwith "Octree lookup returned the wrong entity."

if tree.GetCount() <> 6656 || sim.Cells.Length <> 6656 || sim.Boundaries.Length <> 416 then
    failwith "Unexpected cylinder discretization."

let expectedFaces = HashSet<Entity*Entity>()
for e in sim.Cells do
    let c = cells[e]
    for key in [| c.I-1,c.J,c.K; c.I,c.J-1,c.K; c.I,c.J,c.K-1 |] do
        match positions.TryGetValue key with
        | true, neighbor -> expectedFaces.Add(neighbor,e) |> ignore
        | false, _ -> ()
let actualFaces = HashSet<Entity*Entity>()
for e in sim.Faces do
    let f = faces[e]
    let a, b = cells[f.P], cells[f.Q]
    if not (actualFaces.Add(f.P,f.Q)) then failwith "Duplicate face."
    let area, distance =
        if a.I+1 = b.I && a.J = b.J && a.K = b.K then dy*dz, dx
        elif a.J+1 = b.J && a.I = b.I && a.K = b.K then dx*dz, dy
        elif a.K+1 = b.K && a.I = b.I && a.J = b.J then dx*dy, dz
        else failwith "Face does not connect adjacent cells."
    assertNear "face area" 1e-20 area f.Area
    assertNear "face distance" 1e-16 distance f.Distance
if not (actualFaces.SetEquals expectedFaces) then failwith "Octree face connectivity differs from the original grid."
for e in sim.Boundaries do
    let b = boundaries[e]
    let c = cells[b.Cell]
    match b.Surface with
    | Cathode when c.J = 0 -> ()
    | Anode when c.J = 31 -> ()
    | _ -> failwith "Boundary attached to the wrong axial layer."
    assertNear "electrode area" 1e-20 (dx*dz) b.Area

initialize sim
let phis = Components.get<Phi>()
let sigma = faraday/thermalV * (5.3e-9 + 1.33e-9) * 500.0
let equation j =
    let pa = anode.SolidV-anode.EquilibriumV - 2.0*thermalV*Math.Asinh(j/(2.0*anode.ExchangeCurrent))
    let pc = cathode.SolidV-cathode.EquilibriumV + 2.0*thermalV*Math.Asinh(j/(2.0*cathode.ExchangeCurrent))
    sigma*(pa-pc)/(31.0*dy) - j
let mutable low, high = 0.0, 1000.0
for _ in 1 .. 100 do
    let middle = (low+high)/2.0
    if equation middle > 0.0 then low <- middle else high <- middle
let current = (low+high)/2.0 * 208.0*dx*dz
assertNear "initial anode current" 1e-9 current sim.AnodeCurrent
assertNear "initial cathode current" 1e-9 (-current) sim.CathodeCurrent
let initialAnode, initialCathode = sim.AnodeCurrent, sim.CathodeCurrent
let h2 = Components.get<CH2>()
let o2 = Components.get<CO2>()
let oh = Components.get<COH>()
let na = Components.get<CNa>()
step sim 1.0
let total (get: Entity -> float) = sim.Cells |> Array.sumBy get |> (*) sim.Volume
assertNear "hydrogen balance" 1e-17 (-sim.Time*initialCathode/(2.0*faraday)) (total (fun e -> h2[e].C))
assertNear "oxygen balance" 1e-17 (sim.Time*initialAnode/(4.0*faraday)) (total (fun e -> o2[e].C))
assertNear "hydroxide balance" 1e-14 (500.0*sim.Volume*float sim.Cells.Length - sim.Time*(initialAnode+initialCathode)/faraday) (total (fun e -> oh[e].C))
assertNear "sodium balance" 1e-14 (500.0*sim.Volume*float sim.Cells.Length) (total (fun e -> na[e].C))
if sim.Cells |> Array.exists (fun e -> [| phis[e].P; h2[e].C; o2[e].C; oh[e].C; na[e].C |] |> Array.exists (Double.IsFinite >> not)) then
    failwith "Non-finite state."
for _ in 2 .. 100 do
    step sim 1.0
    if abs (sim.AnodeCurrent + sim.CathodeCurrent) > 1e-9 then
        failwith "Electrode currents do not balance."
if sim.Cells |> Array.exists (fun e -> [| h2[e].C; o2[e].C; oh[e].C; na[e].C |] |> Array.exists (fun c -> not (Double.IsFinite c) || c < 0.0)) then
    failwith "Transport produced invalid concentrations."
printfn "ECS octree topology, equilibrium and transport checks passed."


