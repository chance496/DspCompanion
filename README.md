# DspCompanion

A BepInEx companion mod for Dyson Sphere Program. The runtime plugin does not reference another mod DLL. It uses the base game, BepInEx, and the Harmony assembly provided with BepInEx.

## Repository scope

This private repository tracks the DspCompanion-owned entry points and scripts from `LocalMods/DspCompanion`. It does not include the separate DspLayoutPlanner project, compiled files, game assets, saves, or test backups.

The existing local `Build.ps1` invokes the adjacent development build script with `-CompanionOnly`. This source snapshot by itself is not the separately prepared standalone source export. That is a build-layout distinction, not a dependency on a second installed mod.
