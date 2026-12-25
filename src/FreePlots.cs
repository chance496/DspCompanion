// Jukka Jylänki, MaxRectsBinPack. C# port by Sven Magnus, public domain.
// Pinned source and changes in THIRD-PARTY-NOTICE.txt. This subset subtracts
// fixed obstacles. All geometry remains in local integer grid coordinates.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed class FreePlots
    {
        internal struct Rect
        {
            internal int x, y, width, height;
            internal Rect(int left,int bottom,int w,int h) { x=left; y=bottom; width=w; height=h; }
        }

        private readonly List<Rect> freeRectangles = new List<Rect>();
        internal FreePlots(int width,int height)
        {
            freeRectangles.Add(new Rect(0,0,width,height));
        }

        // Merge adjacent blocked cells before updating maximal empty rectangles.
        // This also bounds the cost of processing a patch of sea to one cut per row.
        internal void ScanRow(int y,int width,Func<int,bool> clear)
        {
            int start=-1;
            for(int x=0;x<=width;++x)
            {
                if (x<width && !clear(x)) { if(start<0)start=x; }
                else if(start>=0)
                {
                    PlaceRect(new Rect(start,y,x-start,1));
                    start=-1;
                }
            }
        }

        internal IEnumerable<Rect> Fits(int width,int height)
        {
            return freeRectangles.Where(r=>r.width>=width && r.height>=height ||
                r.width>=height && r.height>=width);
        }

        internal void PlaceRect(Rect node)
        {
            int numRectanglesToProcess = freeRectangles.Count;
            for (int i = 0; i < numRectanglesToProcess; ++i)
            {
                if (SplitFreeNode(freeRectangles[i], ref node))
                {
                    freeRectangles.RemoveAt(i);
                    --i;
                    --numRectanglesToProcess;
                }
            }

            PruneFreeList();
        }

        private bool SplitFreeNode(Rect freeNode, ref Rect usedNode)
        {
            // Test with SAT if the rectangles even intersect.
            if (usedNode.x >= freeNode.x + freeNode.width || usedNode.x + usedNode.width <= freeNode.x ||
                usedNode.y >= freeNode.y + freeNode.height || usedNode.y + usedNode.height <= freeNode.y)
                return false;

            if (usedNode.x < freeNode.x + freeNode.width && usedNode.x + usedNode.width > freeNode.x)
            {
                // New node at the top side of the used node.
                if (usedNode.y > freeNode.y && usedNode.y < freeNode.y + freeNode.height)
                {
                    Rect newNode = freeNode;
                    newNode.height = usedNode.y - newNode.y;
                    freeRectangles.Add(newNode);
                }

                // New node at the bottom side of the used node.
                if (usedNode.y + usedNode.height < freeNode.y + freeNode.height)
                {
                    Rect newNode = freeNode;
                    newNode.y = usedNode.y + usedNode.height;
                    newNode.height = freeNode.y + freeNode.height - (usedNode.y + usedNode.height);
                    freeRectangles.Add(newNode);
                }
            }

            if (usedNode.y < freeNode.y + freeNode.height && usedNode.y + usedNode.height > freeNode.y)
            {
                // New node at the left side of the used node.
                if (usedNode.x > freeNode.x && usedNode.x < freeNode.x + freeNode.width)
                {
                    Rect newNode = freeNode;
                    newNode.width = usedNode.x - newNode.x;
                    freeRectangles.Add(newNode);
                }

                // New node at the right side of the used node.
                if (usedNode.x + usedNode.width < freeNode.x + freeNode.width)
                {
                    Rect newNode = freeNode;
                    newNode.x = usedNode.x + usedNode.width;
                    newNode.width = freeNode.x + freeNode.width - (usedNode.x + usedNode.width);
                    freeRectangles.Add(newNode);
                }
            }

            return true;
        }

        private void PruneFreeList()
        {
            bool fast=RouteOptions.Active && RouteOptions.PrunePlots;
            bool count=RouteOptions.Counting;
            if (count) ++RouteOptions.Prunes;
            for (int i = 0; i < freeRectangles.Count; ++i)
                for (int j = i + 1; j < freeRectangles.Count; ++j)
                {
                    Rect a=freeRectangles[i], b=freeRectangles[j];
                    if (count) ++RouteOptions.Pairs;
                    bool fallback=!fast || a.width<=0 || a.height<=0 || b.width<=0 || b.height<=0;
                    long areaA=(long)a.width*a.height, areaB=(long)b.width*b.height;
                    if ((fallback || areaA<=areaB && a.width<=b.width && a.height<=b.height) && IsContainedIn(a,b))
                    {
                        freeRectangles.RemoveAt(i);
                        --i;
                        break;
                    }
                    if ((fallback || areaB<=areaA && b.width<=a.width && b.height<=a.height) && IsContainedIn(b,a))
                    {
                        freeRectangles.RemoveAt(j);
                        --j;
                    }
                }
        }

        private static bool IsContainedIn(Rect a, Rect b)
        {
            return a.x >= b.x && a.y >= b.y
                && a.x + a.width <= b.x + b.width
                && a.y + a.height <= b.y + b.height;
        }
    }
}
