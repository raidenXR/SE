#r "../bin/Release/net10.0/SE-core.dll"
#r "../bin/Release/net10.0/SE-physics.dll"

open System
open System.Numerics
open FSharp.Data.UnitSystems.SI.UnitSymbols
open SE.ECS
open SE.Spatial.OctreeFlatten
open SE.Physics.ECS
open SE.Physics.ECS.Solver
open SE.Physics.ECS.Print


T <- T + 50.<K>
cathodeMetalPotential <- -2.85<V>
anodeMetalPotential <- 2.65<V>
cathodeStandardPotential <- -2.828<V>
anodeStandardPotential <- 2.401<V>


// Run only after all geometry has been inserted. This creates the leaf
// entities and the tree entity holding the frozen leaves and species data.
let initializeTree (tree: Octree<Entity>) =
    tree.Iter (fun t i ->
        let u = t[i]
        let e =
            entity()
            |> set {phi = 0.0<V>}
            |> set {di = 1e-6<m^2/s>}
            |> set {v_min = u.v_min; v_max = u.v_max}

        if u.v_min.Z = tree.Root.v_min.Z then
            e |> set Anode |> set (emptyBubble ()) |> ignore

        if u.v_max.Z = tree.Root.v_max.Z then
            e |> set Cathode |> set (emptyBubble ()) |> ignore

        t[i].value <- e
    )

    // Leaves are created consecutively, so the AABB/Phi/Di slices are contiguous.
    let (entities, nodes, litres, faces) = frozenLeaves tree
    let frozen = {Entities = Entities(entities); Nodes = nodes; Litres = litres; Faces = faces}
    let species (value: double<mol/L>) = Array.create entities.Length value

    // Concentrations and rates are stored per species, then per dense leaf index.
    entity()
    |> set tree
    |> set frozen
    |> set {c = [| species 0.0<mol/L>; species 0.0<mol/L>; species 0.5<mol/L>; species 0.5<mol/L>; species 55.6<mol/L> |]}
    |> set {r = Array.init Species (fun _ -> Array.create entities.Length 0.0<mol/(L s)>)}
    |> ignore

let n = 256
let extent = 20.f
let mesh = Octree<Entity>(n/2, 2, Vector3.Zero, extent*Vector3.One)
let next = Octree<Entity>(n/2, 2, Vector3.Zero, extent*Vector3.One)

for nz in 0 .. n-1 do
    for nx in 0 .. n-1 do
        for ny in 0 .. n-1 do
            let coordinate i = (float32 i+0.5f)*extent/float32 n
            let p = Vector3(coordinate nx, coordinate ny, coordinate nz)
            mesh.Put(p, 0u)
            next.Put(p, 0u)

// Put may have collapsed geometry; initialize only the final leaves.
// Tags use AABB contact with root zmin/zmax, not the original insertion index.
initializeTree mesh
initializeTree next
mesh.AssignFlags()
next.AssignFlags()

// printfn "mesh.count: %d" (mesh.GetCount())
// printfn "next.count: %d" (next.GetCount())

let rng = Random 42
let dt = 1.0<s>
let mutable time = 0.0<s>
let mutable current, destination = mesh, next
let initialDissolved, initialAttached, initialDetached = gasInventory H2 current
let initialH2 = initialDissolved + initialAttached + initialDetached

#time
let sw = System.Diagnostics.Stopwatch.StartNew()
sw.Restart()

printfn "potentials:"
printfn "cathode: %g<V>, standard: %g<V>" (cathodeMetalPotential) (cathodeStandardPotential)
printfn "anode: %g<V>, standard: %g<V>" (anodeMetalPotential) (anodeStandardPotential)
Print.header mesh next

for iteration in 1..360 do
    SolvePotential current |> ignore
    Step dt T updateReactionRates current destination
    advanceBubbles dt current destination

    let previous = current
    current <- destination
    destination <- previous
    time <- time+dt

    if iteration % 60 = 0 then
        let dissolved, attached, detached = gasInventory H2 current
        let _, oxygenAttached, oxygenDetached = gasInventory O2 current
        let total = dissolved+attached+detached
        let netNormalVolume = normalGasVolume (total-initialH2)
        printfn "%12.3f | %16s | %16s | %16s | %16s | %16s | %16s | %16s"
            (float (time/60.)) (formatPower(float dissolved)) (formatPower(float attached)) (formatPower(float detached))
            (formatPower(float total)) (formatPower(float oxygenAttached)) (formatPower(float oxygenDetached)) (formatPower(float netNormalVolume))

let anodeCurrent, cathodeCurrent = SolvePotential current
printfn "Final currents: anode %.4g mA, cathode %.4g mA"
    (1e3* float anodeCurrent) (1e3* float cathodeCurrent)
#time

printfn "timelapse: %A" (sw.Elapsed)

// The low illustrative j0 and saturation thresholds normally give no nucleation
// in this very short run. Do not expect visible coverage after just 0.14 seconds.

