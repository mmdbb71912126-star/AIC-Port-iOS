#!/usr/bin/env python3
"""Inject the missing engine class/module registrations into native/engine_stubs/RegisterMonoModules.cpp.

1) Upstream's hand-written stub only registers 99 engine classes; Unity 2022.3's
   libiPhone-lib.a exports more via RegisterUnityClass<T>. Missing ShaderNameRegistry
   leaves gContext[4] null and the first ScriptableRenderContext() crashes
   (EXC_BAD_ACCESS at 0x58 in ShaderNameRegistry::FindShader).

2) The stub's RegisterStaticallyLinkedModulesGranular() only calls 32 of the 63
   RegisterModule_*() functions present in libiPhone-lib.a.  The missing ones
   (ContentLoad, AssetBundle, TextCoreFontEngine, TextCoreTextEngine, Director,
   ...) leave their ModuleSpec frontends null: AssetBundle.LoadFromFile crashed
   in GetAssetBundleFileSystem(), and without ContentLoad the Resources/asset
   loading frontend is not initialized (title screen stays on the grey camera
   clear colour with only the IMGUI touch overlay visible).

The script is idempotent: it adds every module that is not already called.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PATH = os.path.join(ROOT, "native", "engine_stubs", "RegisterMonoModules.cpp")

DECL_ANCHOR = "class NavMeshProjectSettings; template <> void RegisterUnityClass<NavMeshProjectSettings>(const char*);\n"
CALL_ANCHOR = '    RegisterUnityClass<NavMeshProjectSettings>("AI");\n'
MARKER = "// --- Extra engine classes"

MODULE_ANCHOR = "    void RegisterModule_Core();\n    RegisterModule_Core();\n"
MODULE_MARKER = "// --- Extra engine modules"

# High-value RegisterModule_* symbols from libiPhone-lib.a needed for content loading,
# asset bundles and text/font support.  Other optional modules (AR/XR/curl/...) are
# intentionally left out to avoid pulling in extra framework dependencies.
ALL_MODULES = [
    "AssetBundle", "ContentLoad", "Director", "Properties",
    "TextCoreFontEngine", "TextCoreTextEngine",
]

# All exported by libiPhone-lib.a (__Z18RegisterUnityClassI<Name>EvPKc), alphabetical.
CLASSES = [
    "Animation", "AssetBundleManifest", "AudioChorusFilter", "AudioDistortionFilter",
    "AudioEchoFilter", "AudioFilter", "AudioHighPassFilter", "AudioLowPassFilter",
    "AudioReverbFilter", "AudioReverbZone", "AvatarMask", "BaseVideoTexture",
    "BillboardRenderer", "BuoyancyEffector2D", "CapsuleCollider2D", "CompositeCollider2D",
    "ConstantForce", "ConstantForce2D", "CustomCollider2D", "CustomRenderTexture",
    "EdgeCollider2D", "Effector2D", "Flare", "FrictionJoint2D", "Grid", "GridLayout",
    "Halo", "HingeJoint2D", "IConstraint", "Joint2D", "LODGroup", "LensFlare",
    "LightProbeGroup", "LightProbeProxyVolume", "LookAtConstraint", "NavMeshAgent",
    "NavMeshData", "NavMeshObstacle", "OcclusionArea", "OcclusionCullingData",
    "OcclusionCullingSettings", "OcclusionPortal", "OffMeshLink", "ParentConstraint",
    "ParticleSystemForceField", "PhysicMaterial", "PhysicsUpdateBehaviour2D",
    "PlatformEffector2D", "PlayableDirector", "PointEffector2D", "PolygonCollider2D",
    "PositionConstraint", "ProceduralMaterial", "ProceduralTexture", "Projector",
    "RayTracingShader", "RelativeJoint2D", "RotationConstraint", "ScaleConstraint",
    "ShaderNameRegistry", "ShaderVariantCollection", "Skybox", "SliderJoint2D",
    "SparseTexture", "SpringJoint2D", "StreamingController", "SubstanceArchive",
    "SurfaceEffector2D", "TargetJoint2D", "Terrain", "TerrainData", "TerrainLayer",
    "Tilemap", "TilemapCollider2D", "TilemapRenderer", "Tree", "VFXRenderer",
    "VisualEffect", "VisualEffectAsset", "WebCamTexture", "WheelCollider",
    "WheelJoint2D", "WindZone",
]

# GlobalGameManagers first: ShaderNameRegistry (gContext[4]) and OcclusionCullingSettings.
FIRST_CALLS = ["ShaderNameRegistry", "OcclusionCullingSettings"]


def ensure_modules(src):
    """Insert RegisterModule_X declarations + calls for every module not yet called."""
    called = set(re.findall(r"RegisterModule_([A-Za-z0-9_]+)\(\);", src))
    missing = [m for m in ALL_MODULES if m not in called]
    if not missing:
        return src, []
    block = []
    if MODULE_MARKER not in src:
        block.append("\n    " + MODULE_MARKER + " (auto-register everything linked from libiPhone-lib.a)")
    for name in missing:
        block.append(f"    void RegisterModule_{name}();")
        block.append(f"    RegisterModule_{name}();")
    injection = "\n".join(block) + "\n"
    if src.count(MODULE_ANCHOR) != 1:
        raise RuntimeError("module anchor lines not found or not unique in RegisterMonoModules.cpp")
    src = src.replace(MODULE_ANCHOR, MODULE_ANCHOR + injection, 1)
    return src, missing


def main():
    with open(PATH, "r", encoding="utf-8") as f:
        src = f.read()

    changed = False

    if MARKER not in src and "RegisterUnityClass<ShaderNameRegistry>" not in src:
        if src.count(DECL_ANCHOR) != 1 or src.count(CALL_ANCHOR) != 1:
            print("::error::anchor lines not found in RegisterMonoModules.cpp", file=sys.stderr)
            return 1

        decl = [
            "// --- Extra engine classes (all exported by libiPhone-lib.a) ---------------",
            "// Unity's ManagerContext::InitializeClasses() looks these up by name at startup,",
            "// and serialized scenes/assets may reference them. ShaderNameRegistry and",
            "// OcclusionCullingSettings are GlobalGameManagers; without ShaderNameRegistry",
            "// gContext[4] stays null and the first ScriptableRenderContext() crashes.",
        ]
        for name in CLASSES:
            decl.append(f"class {name}; template <> void RegisterUnityClass<{name}>(const char*);")
        decl_block = "\n".join(decl) + "\n\n"

        calls = ["    // Extra engine classes (global managers + scene/component classes)"]
        for name in FIRST_CALLS + [n for n in CLASSES if n not in FIRST_CALLS]:
            calls.append(f'    RegisterUnityClass<{name}>("Core");')
        call_block = "\n".join(calls) + "\n"

        src = src.replace(DECL_ANCHOR, DECL_ANCHOR + "\n" + decl_block[:-1], 1)
        src = src.replace(CALL_ANCHOR, CALL_ANCHOR + "\n" + call_block, 1)
        changed = True
        print(f"[+] Injected {len(CLASSES)} engine class registrations")
    else:
        print("[+] RegisterMonoModules.cpp already has the extra class registrations")

    src, missing = ensure_modules(src)
    if missing:
        changed = True
        print(f"[+] Injected {len(missing)} missing engine module registrations: {', '.join(missing)}")
    else:
        print("[+] All engine modules are already registered")

    if changed:
        with open(PATH, "w", encoding="utf-8") as f:
            f.write(src)
        print(f"[+] Updated {PATH} ({len(src)} bytes)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
