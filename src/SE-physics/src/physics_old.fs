#nowarn "632"
namespace SE.Physics
open SE.Core
open SE.Spatial
open SE.ECS
open System
open System.Numerics
open FSharp.Data.UnitSystems.SI.UnitSymbols

[<Measure>] type g

[<Struct>] type MolecularWeight = {MR:double<g/mol>}
[<Struct>] type HeatOfFormation = {h:double<J/mol>}
[<Struct>] type HeatCapacity = {cp:double<J/mol K>}

[<Struct>]
type Concentration =
    {mol:double<mol/m^3>} with
        static member inline (+)(Ca, Cb) = {mol = Ca.mol + Cb.mol}
        static member inline (*)(a, Cb) = {mol = a * Cb.mol}
        static member inline (*)(Cb, a) = {mol = a * Cb.mol}
        static member inline (/)(Cb, a) = {mol = Cb.mol / a}

[<Struct>]
type Temperature =
    {T:double<K>} with
        static member inline (+)(Ta, Tb) = {T = Ta.T + Tb.T}
        static member inline (-)(Ta, Tb) = {T = Ta.T - Tb.T}
        static member inline (*)(a, Tb) = {T = a * Tb.T}
        static member inline (*)(Tb, a) = {T = a * Tb.T}
        static member inline (/)(Tb, a) = {T = Tb.T / a}

[<Struct>] type Pressure = {mutable P:double}
[<Struct>] type GasConstant = {R:double<J/mol K>}

[<Struct>] type Volume = {vol:double<m^3>}

[<Struct>] type PreExponentialFactor = {A:double}
[<Struct>] type ActivationEnergy = {E:double<J/mol>}
[<Struct>] type ReactionOrder = {n:int}

[<Struct>] type Stoichimetry = {N:int}
// [<Struct>] type Derivative = {mutable dC:double<mol/m^3 s>}

// TAGS --> structs with no fields
type Reactant = struct end
type Product  = struct end
type ControlVolume = struct end

[<Flags>]
type Reaction =
    | Exothermic = 0
    | Endothermic = 1


module Numerics =
    open SE.Spatial.OctreeFlatten

    let diff (c:Components<'T>) (t:Octree<Entity>) (ni:int) =
        let conv (value) =
            let t = value.GetType()
            if not (Microsoft.FSharp.Reflection.FSharpType.IsRecord t) then
                invalidArg (nameof value) "Expected an F# record."

            let first = Microsoft.FSharp.Reflection.FSharpValue.GetRecordFields(value).[0]
            Convert.ToDouble(first, Globalization.CultureInfo.InvariantCulture)
    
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

        let Cx = (-x2)/(x1*(x1+x2))*conv c[i.value] + (x2-x1)/(x1*x2)*conv c[u.value] + x1/(x2*(x1 + x2))*conv c[i'.value]
        let Cy = (-y2)/(y1*(y1+y2))*conv c[j.value] + (y2-y1)/(y1*y2)*conv c[u.value] + y1/(y2*(y1 + y2))*conv c[j'.value]
        let Cz = (-z2)/(z1*(z1+z2))*conv c[l.value] + (z2-z1)/(z1*z2)*conv c[u.value] + z1/(z2*(z1 + z2))*conv c[l'.value]
        (Cx + Cy + Cz)*1.0<m^-1>



    let derivative1 (node:Octree.Node<'T>) (F:Octree.Node<'T> -> double) =
        let u = node[ 0,0,0]
        let a = node[-1,0,0]
        let b = node[+1,0,0]
        let c = node[0,-1,0]
        let d = node[0,+1,0]
        let f = node[0,0,-1]
        let g = node[0,0,+1]

        let xh1 = (Octree.center u).X - (Octree.center a).X |> double
        let xh2 = (Octree.center b).X - (Octree.center u).X |> double
        let yh1 = (Octree.center u).Y - (Octree.center c).Y |> double
        let yh2 = (Octree.center d).Y - (Octree.center u).Y |> double
        let zh1 = (Octree.center u).Z - (Octree.center f).Z |> double
        let zh2 = (Octree.center g).Z - (Octree.center u).Z |> double

        let x = ((xh2 / (xh1 * (xh1 + xh2))) * F(a)) +
                (((xh2 - xh1) / (xh1 * xh2)) * F(u)) -
                ((xh1 / (xh2 * (xh1 + xh2))) * F(b)) 
        let y = ((yh2 / (yh1 * (yh1 + yh2))) * F(c)) +
                (((yh2 - yh1) / (yh1 * yh2)) * F(u)) -
                ((yh1 / (yh2 * (yh1 + yh2))) * F(d)) 
        let z = ((zh2 / (zh1 * (zh1 + zh2))) * F(f)) +
                (((zh2 - zh1) / (zh1 * zh2)) * F(u)) -
                ((zh1 / (zh2 * (zh1 + zh2))) * F(g)) 
        x+y+z

        
    let derivative2 (node:Octree.Node<'T>) (F:Octree.Node<'T> -> double) =
        let u = node[ 0,0,0]
        let a = node[-1,0,0]
        let b = node[+1,0,0]
        let c = node[0,-1,0]
        let d = node[0,+1,0]
        let f = node[0,0,-1]
        let g = node[0,0,+1]

        let xh1 = (Octree.center u).X - (Octree.center a).X |> double
        let xh2 = (Octree.center b).X - (Octree.center u).X |> double
        let yh1 = (Octree.center u).Y - (Octree.center c).Y |> double
        let yh2 = (Octree.center d).Y - (Octree.center u).Y |> double
        let zh1 = (Octree.center u).Z - (Octree.center f).Z |> double
        let zh2 = (Octree.center g).Z - (Octree.center u).Z |> double

        let x = (2.0 / (xh1 * (xh1 + xh2))) * F(a) +
                (2.0 / (xh1 * xh2)) * F(u) -
                (2.0 / (xh2 * (xh1 + xh2))) * F(b) 
        let y = (2.0 / (yh1 * (yh1 + yh2))) * F(c) +
                (2.0 / (yh1 * yh2)) * F(u) -
                (2.0 / (yh2 * (yh1 + yh2))) * F(d) 
        let z = (2.0 / (zh1 * (zh1 + zh2))) * F(f) +
                (2.0 / (zh1 * zh2)) * F(u) -
                (2.0 / (zh2 * (zh1 + zh2))) * F(g) 
        x+y+z
        

// module Kinetics =

//     let rate_constant (A:double) (Ea:double<J/mol>) (R:double<J/mol K>) (T:double<K>) =
//         A * exp(-Ea / (R * T))

//     let update_temperature (T:double<K>) (H:double<J/mol>) (cp:double<J/mol K>) =
//         if cp > 0.0<J/mol K> then
//             T + (H / cp)
//         else
//             T

//     let reaction_rate (A:double) (E:double<J/mol>) (cv:Entity) (reactants:Span<Entity>) =
//         let stoichiometry = Components.get<Stoichimetry>()
//         let C = Components.get<Concentration>()
//         let T = (Components.get<Temperature>()[cv]).T
//         let R = (Components.get<GasConstant>()[cv]).R
//         let mutable concentration_term = 1.0

//         for r in reactants do
//             concentration_term <- concentration_term * (pown (double C[r].mol) stoichiometry[r].N)

//         concentration_term * (rate_constant A E R T) * (1.0<mol/m^3 s>)
        

//     let calculate_derivatives A k cv (reactants:Span<Entity>) (products:Span<Entity>) =
//         let S = Components.get<Stoichimetry>()
//         // let C = Components.get<Concentration>()
//         let dC = Components.get<Derivative>()
//         let rate = reaction_rate A k cv reactants 
        
//         for r in reactants do
//             dC[r].dC <- dC[r].dC - double(S[r].N) * rate

//         for p in products do
//             dC[p].dC <- dC[p].dC + double(S[p].N) * rate


//     let integration_step () =
//         failwith "NOT IMPLEMENTED"


//     let update_concentrations (reactants:Span<Entity>) (products:Span<Entity>) (dt:double<s>) =
//         let C = Components.get<Concentration>()
//         let dC = Components.get<Derivative>()
        
//         for r in reactants do
//            C[r].mol <- C[r].mol + (dC[r].dC * dt)
    
//         for p in products do
//            C[p].mol <- C[p].mol + (dC[p].dC * dt)
    
//     // ignore that part, it will as a system for each different reaction
//     // let derivatives (reactants:Entities) (products:Entities) =
//         // ()


type Concentrations = System.Collections.Generic.Dictionary<Entity, double<mol/m^3>>
type Derivatives = System.Collections.Generic.Dictionary<Entity, double<mol/m^3 s>>


module Pools = 
    let private concentrations_pool = System.Collections.Concurrent.ConcurrentQueue<Concentrations>()
    let private derivatives_pool = System.Collections.Concurrent.ConcurrentQueue<Derivatives>()
    let private species_pool = System.Collections.Concurrent.ConcurrentQueue<ResizeArray<Entity>>()

    let concentrations_rent () =
        let mutable _concentrations: Concentrations = null
        match concentrations_pool.TryDequeue(&_concentrations) with
        | true -> _concentrations
        | false -> new Concentrations()

    let concentrations_return (concentrations:Concentrations) =
        concentrations.Clear()
        concentrations_pool.Enqueue(concentrations) 

    let derivatives_rent () =
        let mutable _derivatives: Derivatives = null
        match derivatives_pool.TryDequeue(&_derivatives) with
        | true -> _derivatives
        | false -> new Derivatives()

    let derivatives_return (derivatives:Derivatives) =
        derivatives.Clear()
        derivatives_pool.Enqueue(derivatives) 

    let species_rent () =
        let mutable _species: ResizeArray<Entity> = null
        match species_pool.TryDequeue(&_species) with
        | true -> _species
        | false -> new ResizeArray<Entity>()

    let species_return (species:ResizeArray<Entity>) =
        species.Clear()
        species_pool.Enqueue(species) 


module KineticsDSL = 

    let rate_constant (A:double) (Ea:double<J/mol>) (R:double<J/mol K>) (T:double<K>) =
        A * exp(-Ea / (R * T))
        
    let reaction_rate_DSL (A:double) (E:double<J/mol>) (cv:Entity) (reactants:list<double*Entity>) =
        let C = Components.get<Concentration>()
        let T = (Components.get<Temperature>()[cv]).T
        let R = (Components.get<GasConstant>()[cv]).R
        let mutable concentration_term = 1.0

        for (a,r) in reactants do
            concentration_term <- concentration_term * Math.Pow(double C[r].mol, a)

        concentration_term * (rate_constant A E R T) * (1.0<mol/m^3 s>)
        

    let calculate_derivatives_DSL A k cv (reactions:list<list<double*Entity> * list<double*Entity>>) =
        // let derivatives = Derivatives()
        let derivatives = Pools.derivatives_rent()
        
        for (reactants,products) in reactions do
            for (_,r) in reactants do ignore (derivatives.TryAdd(r, 0.0<mol/m^3 s>))
            for (_,p) in products do  ignore (derivatives.TryAdd(p, 0.0<mol/m^3 s>))

        for (reactants,products) in reactions do
            let rate = reaction_rate_DSL A k cv reactants 
        
            for (a,r) in reactants do
                derivatives[r] <- derivatives[r] - a * rate 

            for (b,p) in products do
                derivatives[p] <- derivatives[p] + b * rate 

        derivatives
        


    let update_concentrations_DSL (concentrations:Concentrations) (derivatives:Derivatives) (dt:double<s>) =
        let C = Components.get<Concentration>()

        for e in derivatives.Keys do
            C[e] <- {mol = concentrations[e] + derivatives[e] * dt}


    let get_species reactions =
        // let species = ResizeArray<Entity>()
        let species = Pools.species_rent()
        for reaction in reactions do
            let (rs,ps) = reaction
            for (_,e) in rs do species.Add(e) 
            for (_,e) in ps do species.Add(e) 
        let _array = species.ToArray()
        Pools.species_return species
        Array.distinct(_array)
    

    // let integrate_step_DSL A k cv reactions (dt:double<s>) (H:double<J/mol>) (cp:double<J/mol K>) =
    let integrate_step_DSL A k cv (reactions:list<list<double*Entity>*list<double*Entity>>) (dt:double<s>) =
        let C = Components.get<Concentration>()
        let T = Components.get<Temperature>()
        let E = get_species reactions
        
        // store initiali concentrations
        let y =
            // let c = Concentrations()
            let c = Pools.concentrations_rent()
            for e in E do ignore (c.TryAdd(e, C[e].mol))
            c
        
        // k1
        let k1 = calculate_derivatives_DSL A k cv reactions

        // k2
        update_concentrations_DSL y k1 (dt / 2.)
        let k2 = calculate_derivatives_DSL A k cv reactions

        // k3
        update_concentrations_DSL y k2 (dt / 2.)
        let k3 = calculate_derivatives_DSL A k cv reactions
        
        // k4
        update_concentrations_DSL y k3 dt
        let k4 = calculate_derivatives_DSL A k cv reactions

        // let species = Seq.concat [k1.Keys; k2.Keys; k3.Keys; k4.Keys] |> Seq.distinct
        // let species = k1.Keys
        for e in E do
            C[e] <- {mol = y[e] + (dt / 6.) * ((k1[e] + 2.*k2[e] + 2.*k3[e] + k4[e]))}

            if C[e].mol < 0.<mol/m^3> then
                C[e] <- {mol = 0.<mol/m^3>}

        Pools.concentrations_return y
        Pools.derivatives_return k1
        Pools.derivatives_return k2
        Pools.derivatives_return k3
        Pools.derivatives_return k4


    let measure_H_DSL (cv:Entity) (species:Span<Entity>) (H:Span<double<J>>) (v:double<m^3>) =
        let C = Components.get<Concentration>()
        let mutable m = 0.<mol/m^3>
        let mutable h = 0.<J/mol>
        
        for i in 0..species.Length-1 do
            let e = species[i]
            m <- m + C[e].mol
            h <- h + H[i] / (m * v)    
        h
        
    let update_temperature_DSL (T:double<K>) (H:double<J/mol>) (cp:double<J/mol K>) =
        if cp > 0.0<J/mol K> then
            T + (H / cp)
        else
            T

    // let (..) (a:double) (e:Entity) = (a,e)
    // let ( ** ) (a:double) (e:Entity) = (a,e)
    // let ( ++ ) (a:double*Entity) (b:double*Entity) = [a;b]
    // let (+) (a:double*Entity) (b:list<double*Entity>) = [a]@b
    // let (+) (a:list<double*Entity>) (b:list<double*Entity>) = a@b

    // let (<=>) (reactants:list<double*Entity>) (product:double*Entity) =
    //     // let c0 = List.unzip reactants |> fst
    //     // let r0 = List.unzip reactants |> snd
    //     // (c0,r0, fst product, snd product)
    //     (reactants,product)
            
    let inline (<=>) (reactants:list<double*Entity>) (products:list<double*Entity>) =
        (reactants, products)
            
            
