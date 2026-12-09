# V12.Basic

A **batteries-included companion library** for the V12 engine that provides standard gameplay components and systems. This is the layer most game code uses, sitting on top of `V12.Core`.

**Source:** Git submodule from `https://forgejo.finite.ovh/Finite/V12.Basic`

## Components

### Player Components

| File | Purpose |
|---|---|
| `PlayerComponent.cs` | Core player element -- manages input consumption, yaw/pitch rotation, mouse look, teleportation |
| `DesktopPlayerComponent.cs` | Desktop-specific player variant |
| `VRPlayerComponent.cs` | VR-specific player variant |

### Gameplay Components

| File | Purpose |
|---|---|
| `CameraComponent.cs` | Camera component -- FOV, near/far clip, current-camera flag |
| `LocomotionComponent.cs` | Movement controller -- walk/sprint/jump speeds, grounded state, velocity, look sensitivity |
| `HealthComponent.cs` | Health pool with max HP and invincibility |

### Physics Components

| File | Purpose |
|---|---|
| `PhysicsBodyComponent.cs` | Wraps a physics body (rigid/kinematic), links V12 elements to physics simulation |
| `RigidBodyComponent.cs` | Dynamic rigid body -- mass, gravity scale, isKinematic |

### Interaction Components

| File | Purpose |
|---|---|
| `LaserInteraction.cs` | VR laser pointer interaction support |

### Controller UI

| File | Purpose |
|---|---|
| `UI/RadialMenuComponent.cs` | Input-free radial menu. Owns items, selection, open state and the Paper tree; ring or pie layout with an optional selection outline, usable in screen-space or a 3D world canvas. |
| `UI/RadialMenuControllerComponent.cs` | Optional gamepad add-on. Opens on a two-bumper combo or a single button, picks with the chosen stick and confirms on release. Drives any `IRadialMenu`; two add-ons can sit on one pad with LB/left stick and RB/right stick. |
| `UI/OnScreenKeyboardComponent.cs` | Draggable, minimisable Paper keyboard for controller and touch text entry. Sends normal `Char` and key events to the focused text field; no host-specific text plumbing. |

The radial menu has no built-in input. For a screen-space tool wheel, put
`RadialMenuComponent` and `RadialMenuControllerComponent` on the same element
under an overlay canvas. For a world-space wheel, put only the menu under a
`CanvasComponent` with `ScreenSpace="False"`, leave `CenterOnOwner` false, and
call `Open`, set `SelectedIndex`, and `Confirm` from game code. Any custom menu
can implement `IRadialMenu` and reuse `RadialMenuControllerComponent` when a pad
should drive it.

## Systems

| File | Purpose |
|---|---|
| `LocomotionSystem.cs` | Processes `LocomotionComponent` -- applies movement, gravity, jumping, sprinting |
| `PhysicsLocomotionSystem.cs` | Physics-based movement (integrates with BepuPhysics via the physics backend) |
| `PhysicsService.cs` | Physics simulation service |
| `CameraControlSystem.cs` | Camera look/orbit logic |
| `PickupSystem.cs` | VR/desktop grab/interact -- laser pointing + selection |
| `ButtonSystem.cs` | UI button interaction detection |
| `ScriptSystem.cs` | Lua script execution via MoonSharp |

## Registry

`BasicRegistry.cs` is a convenience static class that bulk-registers all Basic systems into a `GameRoot` in one call.

## Building & Scene API

Two convenience layers for building scenes quickly: `V12.Basic.Building` (programmatic) and `V12.Basic.Scene` (source-driven).

### Programmatic building (`V12.Basic.Building`)

| Helper | Purpose |
|---|---|
| `element.AddMesh/AddCollider/AddPhysics/AddMaterial/AddTags` | Attach standard components; each returns the component for chaining |
| `element.AddPointLight/AddSpotLight/AddDirectionalLight` | Lights |
| `element.SetTransform/SetPosition/SetRotation`, `GetOrAdd<T>()` | Transform + generic component access |
| `world.SpawnBox/SpawnSphere/SpawnCapsule/SpawnCylinder/SpawnPlane/SpawnPrimitive` | Mesh + collider + physics in one call |
| `world.AddGround/AddBoundaryWalls/SpawnBoxStack/SpawnGrid/AddSpawnPoint/AddSun` | Level scaffolding |
| `world.SpawnPlayer3D(...)` | Player + locomotion + camera (camera auto-created on attach; if a scene already authors a `PlayerCamera3D` child, it is adopted instead of duplicated) |
| `new ElementBuilder("Crate").Box().Dynamic().Material(...).At(...).Build(world)` | Fluent builder (composes the above) |
| `world.SyncLocalTransforms()` | Obsolete no-op; elements own their pose in `LocalTransform` |

```csharp
world.AddGround(size: 40f, topY: 0f);
world.SpawnBoxStack(new Vector3(0, 0.5f, 0), 3, 1f);
new ElementBuilder("Crate").Box(1, 1, 1).Dynamic().At(4, 0.5f, 0).Build(world);
world.PersistentWorld.SpawnPlayer3D(at: new Vector3(0, 1.5f, 0));
```

### Source-driven scenes (`V12.Basic.Scene`)

Load a WorldML scene, then find and bind code to its elements — the editor-authoring → code loop:

| Helper | Purpose |
|---|---|
| `root.LoadSceneFromXml/File/Resource(...)` | Scene XML → `World` |
| `world.Find(name)`, `FindAll`, `FindByPath`, `FindByTag`, `Require`, `Enumerate()`, `FindComponent<T>(name)` | Element lookup (case-insensitive) |
| `world.Bind().On(name, ...).OnTag(tag, ...).On<TC>(name, ...).OnPath(path, ...).Auto()` | Bind handlers by name/tag/path/component; runs now and as content is added |

```csharp
world.Bind()
     .On("SpawnBoxButton", e => e.GetComponent<ButtonComponent>().OnPressed = SpawnBox)
     .On<HealthComponent>("Boss", h => h.MaxHealth = 500)
     .OnTag("enemy", e => e.AddComponent(new HealthComponent(50)))
     .Auto();
```

It is world-agnostic, so it binds to worlds loaded from a `.v12pak` (via V12.Pak's `GameRoot.LoadPak`) the same way.

## Documentation

- `libs/V12/Docs/WorldML.tex`: WorldML format reference.
- `libs/V12/Docs/WORLDML_BINDINGS.md`: WorldML parser/serializer pipeline and the property, scene, and script binding layers.

## Dependencies

- Project reference: `V12.Core` (from `libs/V12/`)
- Targets .NET 10
