using System;
using System.Collections.Generic;
using System.Linq;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // Sections share the original directed lanes. Turning alternate sections
    // by 180 degrees reverses their port order and lets each belt turn without
    // a crossing, splitter or extra Icarus delivery.
    internal sealed class ConnectedRows
    {
        internal sealed class Row
        {
            internal readonly int Count, Width, X, Y, Sign;

            internal Row(int count, int width, int x, int y, int sign)
            {
                Count=count; Width=width; X=x; Y=y; Sign=sign;
            }

            internal Cell Position(int x,int y)
            {
                return new Cell(X+Sign*x,Y+Sign*y);
            }
        }

        internal readonly Row[] Rows;
        internal readonly int Width, Height;
        private readonly int[] lanes;

        internal ConnectedRows(int count, int pitch, int min, int max, int[] offsets, int columns, int gap)
            : this(Divide(count,columns),pitch,min,max,offsets,null,new[] { gap }) { }

        private static int[] Divide(int count, int columns)
        {
            if (columns < 1 || columns >= count) throw new ArgumentException("Invalid section width");
            return Enumerable.Range(0,1+(count-1)/columns).Select(i => Math.Min(columns,count-i*columns)).ToArray();
        }

        // Each row has its own left edge. Adjacent sections share only a
        // turn, which must clear the farther of their two outer sockets.
        internal ConnectedRows(int[] sizes, int pitch, int min, int max, int[] offsets, int[] starts, int[] gaps)
        {
            if (sizes.Length < 2 || sizes.Any(n => n < 1) || pitch < 1 ||
                starts != null && starts.Length != sizes.Length ||
                gaps.Length != 1 && gaps.Length != sizes.Length-1 || gaps.Any(gap => gap < 2) ||
                offsets.Length == 0 || offsets.Distinct().Count()!=offsets.Length ||
                offsets.Any(y => y < min || y > max)) throw new ArgumentException("Invalid production section dimensions");
            lanes=offsets;
            Rows=new Row[sizes.Length];
            int outside=1+lanes.Length;
            int columns=sizes.Max();
            if (starts == null)
                starts = sizes.Select((n,i) => (i&1)==0 ? 0 : pitch*(columns-n)).ToArray();
            var ends = starts.Select((x,i) => x+pitch*sizes[i]+1).ToArray();
            int left=starts.Min(), right=ends.Max(), yBase=0;
            for (int i=1; i<Rows.Length; i++)
            {
                if ((i&1)==1) right=Math.Max(right,Math.Max(ends[i-1],ends[i])+outside);
                else left=Math.Min(left,Math.Min(starts[i-1],starts[i])-outside);
            }
            Width=right-left+1;
            for (int i=0; i<Rows.Length; i++)
            {
                bool forward=(i&1)==0;
                if (i>0) yBase+=max-min+gaps[gaps.Length==1 ? 0 : i-1];
                Rows[i]=new Row(sizes[i],sizes[i]*pitch+2,(forward ? starts[i] : ends[i])-left,
                    yBase+(forward ? -min : max),forward ? 1 : -1);
            }
            Height=yBase+max-min+1;
        }

        internal bool Contains(Cell cell)
        {
            return cell.X>=0 && cell.X<Width && cell.Y>=0 && cell.Y<Height;
        }

        // Return only the new cells. The original port tiles stay in place.
        internal IEnumerable<Cell> Join(int row,int lane)
        {
            var a=Rows[row];
            var b=Rows[row+1];
            var start=a.Position(a.Width-1,lane);
            var end=b.Position(0,lane);
            int inside=lanes.Count(y => a.Sign*(y-lane)>0);
            int edge=(a.Sign>0 ? Math.Max(start.X,end.X) : Math.Min(start.X,end.X))+a.Sign*(2+inside);
            for(int x=start.X+a.Sign; x!=edge; x+=a.Sign) yield return new Cell(x,start.Y);
            for(int y=start.Y; y<=end.Y; y++) yield return new Cell(edge,y);
            for(int x=edge-a.Sign; x!=end.X; x-=a.Sign) yield return new Cell(x,end.Y);
        }
    }
}
