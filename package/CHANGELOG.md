# Changelog

## 1.1.0
* Fixed: transparent texture areas (eyelashes, eye highlights, hair tips, lace...) were drawn as jagged black shapes.
  - Every shader is now test-rendered in-game before use. Only methods that really respect alpha are used:
    cut-out if the game supports it, otherwise smooth alpha blending on just the partly transparent triangles.
  - Transparency stored in VRM 0.x MToon settings is now read, and texture alpha is detected even when a
    material is marked opaque.
* New Display options: Transparency (Auto / Sharp / Smooth) and the method currently in use.

## 1.0.0
* First release: VRM 0.x / 1.0 loading, humanoid animation retargeting, automatic height matching,
  texture-to-equipment-slot assignment, spring bones, blinking, and an in-game menu (F8).
