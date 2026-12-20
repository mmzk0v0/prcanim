# PRCAnim

A timeline-based animation system for Unity. Made by mimizuku.

Tested with Unity 6 or later.

## Installation

Add this URL in Unity Package Manager:

`https://github.com/mmzk0v0/prcanim.git#0.2.0`

## Features

- Build timelines with `Do`, `Wait`, `Repeat`, and `Fall`.
- Animate material properties, UI images, transforms, and colors.
- Coordinate timelines with tags, `Jump`, `Hold`, `Break`, and nested timelines.
- React to state changes with `Watch` and `Unwatch`, and run callbacks with `Call`.
- Animate transforms in world or local space with `Pos` and `LocalPos`.

See `Usage/Sample.cs` for examples.

## Running local tests

The standalone test harness uses .NET 10 and the Unity stubs under `Tests~`:

```powershell
dotnet run --configuration Release --project Tests~\PRCAnim.LocalTests.csproj
```

The command exits with a non-zero status if any check fails, so it can also be
used as a CI step.

## Changelog

### 0.2.0

- Added `Watch`/`Unwatch` and `Call` timeline steps.
- Added local-position and direct `Graphic` color operation builders.
- Improved active-operation conflict lookup, track cleanup, and update performance.

### 0.1.1

- Fixed package installation documentation.

### 0.1.0

- Added the timeline runtime, operation builders, and PlayerLoop integration.
- Added sample timelines and Git URL installation instructions.
- Added the Unity UI dependency.

### 0.0.1

- Initial package structure for PRCAnim.
