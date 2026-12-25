using System;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Unloaded planets have no renderer to orient the belt. Use the
    // commissioned path's samples, including the two ends of a new join.
    internal static class BeltHeading
    {
        internal static Quaternion FromPath(CargoPath path,BeltComponent segment)
        {
            int first=segment.segIndex, last=first+segment.segLength-1;
            if(path==null || path.id!=segment.segPathId || first<0 || last<first ||
                last>=path.pathLength || path.pointPos==null || last>=path.pointPos.Length)
                throw new InvalidOperationException("시공된 벨트의 화물 경로를 찾지 못했습니다.");
            var begin=path.pointPos[first];
            var end=path.pointPos[last];
            var up=(begin+end)*.50016f;
            return (end-begin).magnitude>.6f ? Quaternion.LookRotation(end-begin,up)
                : Quaternion.LookRotation(up)*Quaternion.Euler(90,0,0);
        }
    }
}
