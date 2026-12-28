using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The native mining action gets ore and vegetation from its player's
    // factory, but consults the camera's planet for its gas-world guard.
    // Localize just those calls. Never change GameMain or global audio.
    [HarmonyPatch(typeof(PlayerAction_Mine),"GameTick")]
    internal static class WorkerMining
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var local=AccessTools.PropertyGetter(typeof(GameMain),"localPlanet");
            var planet=AccessTools.PropertyGetter(typeof(AutomationActor),"Planet");
            var sound=AccessTools.Method(typeof(VFAudio),"Create",new[]{typeof(int),typeof(Transform),
                typeof(Vector3),typeof(bool),typeof(int),typeof(int),typeof(long)});
            var effect=AccessTools.Method(typeof(VFEffectEmitter),"Emit",new[]{typeof(int),typeof(Vector3),typeof(Quaternion)});
            // Without the planet substitution a distant worker uses the human's gas world.
            bool localized=false;
            int sounds=0,effects=0;
            foreach (var op in instructions)
            {
                if (op.opcode==OpCodes.Call)
                {
                    if (local!=null && planet!=null && Equals(op.operand,local)) { op.operand=planet; localized=true; }
                    else if (Equals(op.operand,sound)) { op.operand=AccessTools.Method(typeof(WorkerMining),"Sound"); sounds++; }
                    else if (Equals(op.operand,effect)) { op.operand=AccessTools.Method(typeof(WorkerMining),"Effect"); effects++; }
                }
                yield return op;
            }
            if(!localized) throw new MissingMethodException("DSP Companion cannot localize PlayerAction_Mine.GameTick");
            if(sounds!=3 || effects!=3)
                Companion.HookFailure("mining effects",new MissingMethodException("Replaced audio="+sounds+" effects="+effects));
        }

        private static void Effect(int id,Vector3 position,Quaternion rotation)
        {
            if (!AutomationActor.Away) VFEffectEmitter.Emit(id,position,rotation);
        }

        private static VFAudio Sound(int id,Transform parent,Vector3 position,bool play,int group,int index,long tick)
        {
            return AutomationActor.Away ? null : VFAudio.Create(id,parent,position,play,group,index,tick);
        }
    }
}
