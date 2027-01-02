using System.Numerics;

namespace Sparrow;

// A layered heightfield. Each span represents a walkable patch; stacked
// floors have separate vertices, connectivity and clearance. Only static
// world geometry is baked. No actor, user setting or travel intent lives here.
internal sealed partial class AtlasMesh
{
    private const int Side=64, Limit=8_000_000;
    private const float Clearance=1.58f;
    private readonly record struct Cell(short X,short Z,float Height);
    private readonly Cell[] points;
    private readonly Dictionary<int,int[]> pages = new();
    private readonly int[] group;
    private readonly byte[] links;
    private readonly float size, climb;
    internal int Count => points.Length;
    internal int Triangles { get; }
    internal int Sources { get; }
    internal float Pitch => size;
    private static int Page(int x,int z) => ((x>>6)<<16) | ((z>>6)&65535);
    private static int Slot(int x,int z) => ((z&63)<<6)|(x&63);
    private static readonly (int x,int z)[] Off = [(1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(-1,-1),(1,-1)];

    internal static AtlasMesh Bake(IEnumerable<AtlasTriangle> geometry,float pitch=.625f,CancellationToken cancel=default)
    {
        var raster=new Raster(pitch,cancel);
        foreach(var t in geometry) raster.Emit(t);
        return raster.Finish(1);
    }

    private AtlasMesh(Cell[] cells,float pitch,int triangles,int files,CancellationToken cancel)
    {
        if(cells.Length is 0 or >Limit || pitch is < .4f or > 2 || !float.IsFinite(pitch))
            throw new InvalidDataException("无有效地表");
        points=cells; size=pitch; climb=Math.Min(.92f,.28f+.72f*pitch);
        Triangles=triangles; Sources=files;
        links=new byte[Count];
        group=new int[Count];
        int lastKey=int.MinValue;
        int[]? page=null;
        for(int i=0;i<Count;i++)
        {
            if((i&8191)==0) cancel.ThrowIfCancellationRequested();
            var p=cells[i];
            int key=Page(p.X,p.Z);
            if(key!=lastKey || page==null)
            {
                if(pages.Count>=8192 || !pages.TryAdd(key,page=new int[Side*Side]))
                    throw new InvalidDataException("碰撞区域索引异常");
                lastKey=key;
            }
            int slot=Slot(p.X,p.Z);
            if(page[slot]==0) page[slot]=i+1;
            else if(i==0 || cells[i-1].X!=p.X || cells[i-1].Z!=p.Z ||
                    p.Height-cells[i-1].Height<Clearance-.02f)
                throw new InvalidDataException("无效楼层");
            group[i]=-1;
        }
        // Only join horizontal neighbours here. A diagonal also has to pass
        // both adjacent orthogonal steps, so corners cannot be cut.
        for(int i=0;i<Count;i++)
        {
            if((i&8191)==0) cancel.ThrowIfCancellationRequested();
            var p=points[i];
            for(int d=0;d<2;d++)
            {
                int n=Find(p.X+Off[d].x,p.Z+Off[d].z,p.Height,climb);
                if(n<0) continue;
                var q=points[n];
                if(Find(p.X,p.Z,q.Height,climb)!=i) continue;
                links[i]|=(byte)(1<<d); links[n]|=(byte)(4<<d);
                int a=Root(i), b=Root(n);
                if(a==b) continue;
                if(group[a]>group[b]) (a,b)=(b,a);
                group[a]+=group[b]; group[b]=a;
            }
        }
        for(int i=0;i<Count;i++)
            if(group[i]>=0) group[i]=Root(i);
    }

    private int Root(int n)
    {
        while(group[n]>=0)
        {
            if(group[group[n]]>=0) group[n]=group[group[n]];
            n=group[n];
        }
        return n;
    }
    private int Component(int id)=>group[id]<0?id:group[id];
    private int First(int x,int z) => pages.TryGetValue(Page(x,z),out var p)?p[Slot(x,z)]-1:-1;
    private bool Same(int i,int x,int z) => (uint)i<(uint)Count && points[i].X==x && points[i].Z==z;
    private int Find(int x,int z,float h,float limit)
    {
        int found=-1;
        for(int i=First(x,z);Same(i,x,z);++i)
        {
            float diff=Math.Abs(points[i].Height-h);
            if(diff>limit) continue;
            found=i; limit=diff;
        }
        return found;
    }
    private Vector3 At(int i)=>new(points[i].X*size,points[i].Height,points[i].Z*size);

    private int Move(int i,int d)
    {
        var p=points[i];
        if(d<4)
            return (links[i]&(1<<d))==0?-1:Find(p.X+Off[d].x,p.Z+Off[d].z,p.Height,climb);
        int a=d-4,b=(a+1)&3;
        if((links[i]&(1<<a))==0 || (links[i]&(1<<b))==0) return -1;
        int j=Move(i,a),k=Move(i,b);
        if(j<0 || k<0) return -1;
        int end=Move(j,b);
        return end>=0 && end==Move(k,a) && Math.Abs(points[end].Height-p.Height)<=climb*1.42f?end:-1;
    }

    private int Snap(Vector3 p,float radius,int component=-1)
    {
        if(!float.IsFinite(p.LengthSquared()) || p.LengthSquared()>1e8f || !(radius>0 && radius<=64)) return -1;
        int cx=(int)MathF.Round(p.X/size),cz=(int)MathF.Round(p.Z/size);
        int n=(int)MathF.Ceiling(radius/size);
        int best=-1;
        float cost=float.MaxValue;
        for(int z=cz-n;z<=cz+n;z++) for(int x=cx-n;x<=cx+n;x++)
        for(int i=First(x,z);Same(i,x,z);i++)
        {
            if(links[i]==0 || component>=0 && component!=Component(i)) continue;
            Vector3 delta=At(i)-p;
            float sq=delta.LengthSquared();
            if(sq>radius*radius || Math.Abs(delta.Y)>Math.Min(radius,1.55f)) continue;
            float rank=sq+delta.Y*delta.Y*2;
            if(rank<cost) {best=i;cost=rank;}
        }
        return best;
    }
    internal Vector3? Project(Vector3 p,float radius=3) => Snap(p,radius) is >=0 and var n?At(n):null;
    internal bool Connected(Vector3 a,Vector3 b)
    {
        int start=Snap(a,2.7f);
        return start>=0 && Snap(b,2.7f,Component(start))>=0;
    }

    // For a 2D map pin outside the loaded scene, consider only the current
    // connected component. Ambiguous overlapping floors require live data.
    internal bool Pin(Vector3 from,Vector3 near,out Vector3 floor)
    {
        floor=default;
        int start=Snap(from,2.7f);
        if(!float.IsFinite(near.LengthSquared()) || near.LengthSquared()>1e8f) return false;
        int root=start<0?-1:Component(start);
        if(root<0 || -group[root]<256)
        {
            // A garden patch may only cover a couple of squares. Prefer
            // the largest nearby road for an ambiguous two-dimensional pin.
            foreach(int id in RoadEnds(from,9,2.5f,default).Keys)
                if(root<0 || group[id]<group[root]) root=id;
        }
        int cx=(int)MathF.Round(near.X/size),cz=(int)MathF.Round(near.Z/size);
        float best=float.PositiveInfinity;
        for(int z=cz-1;z<=cz+1;z++) for(int x=cx-1;x<=cx+1;x++)
        for(int i=First(x,z);Same(i,x,z);i++)
        {
            if(Component(i)!=root) continue;
            var pos=At(i);
            float distance=new Vector2(pos.X-near.X,pos.Z-near.Z).LengthSquared();
            if(distance>size*size*.82f) continue;
            if(float.IsFinite(best) && Math.Abs(floor.Y-pos.Y)>1.5f) return false;
            if(distance<best){floor=near with {Y=pos.Y};best=distance;}
        }
        return float.IsFinite(best);
    }

    // A bounded view of one walkable sheet. Projection never changes the mesh
    // and never draws inferred links across an unmeasured cell.
    internal readonly record struct Strip(Vector2 Start,Vector2 End);
    internal sealed record FloorMap(Vector3 Center,int West,int North,int Width,int[] Cells,
        Strip[] Ground,Strip[] Edges,Vector2[] Floors,Vector2[] Walls,bool Debug);

    private int FloorAnchor(Vector3 p)
    {
        int id=Snap(p,Math.Clamp(size*1.4f,1.1f,1.8f));
        return id>=0 && MathF.Abs(p.Y-points[id].Height)<.76f ? id : -1;
    }

    internal bool OnSheet(FloorMap tile,Vector3 p)
    {
        int id=FloorAnchor(p);
        if(id<0) return false;
        var cell=points[id];
        int x=cell.X-tile.West,z=cell.Z-tile.North;
        return (uint)x<tile.Width && (uint)z<tile.Width && tile.Cells[z*tile.Width+x]==id+1;
    }

    internal FloorMap? Chart(Vector3 p,bool debug,CancellationToken token)
    {
        int start=FloorAnchor(p);
        if(start<0) return null;
        int radius=Math.Min(70,(int)MathF.Ceiling(56f/size)), width=radius*2+1;
        int west=points[start].X-radius,north=points[start].Z-radius;
        float height=points[start].Height;
        var cells=new int[width*width];
        var queue=System.Buffers.ArrayPool<int>.Shared.Rent(cells.Length);
        try
        {
            int head=0,tail=0;
            queue[tail++]=start;
            cells[radius*width+radius]=start+1;
            while(head<tail)
            {
                if((head&255)==0) token.ThrowIfCancellationRequested();
                int id=queue[head++];
                var a=points[id];
                for(int d=0;d<4;d++)
                {
                    if((links[id]&(1<<d))==0) continue;
                    int x=a.X+Off[d].x-west,z=a.Z+Off[d].z-north;
                    if((uint)x>=width || (uint)z>=width || cells[z*width+x]!=0) continue;
                    int n=Move(id,d);
                    // Never let a connected staircase paint a different floor
                    // over this one. The clipping height itself isn't a wall.
                    if(n<0 || Find(west+x,north+z,height,4f)!=n) continue;
                    cells[z*width+x]=n+1;
                    queue[tail++]=n;
                }
            }
        }
        finally { System.Buffers.ArrayPool<int>.Shared.Return(queue); }

        var ground=new List<Strip>();
        var edges=new List<Strip>();
        var floors=new List<Vector2>();
        var walls=new List<Vector2>();
        Vector2 Corner(int x,int z)=>new((west+x-.5f)*size,(north+z-.5f)*size);
        // Coalesce strips of filled cells and consecutive unlinked sides. A
        // crop boundary or a change in viewing height must not become a fence.
        for(int row=0;row<width;row++)
        {
            token.ThrowIfCancellationRequested();
            int begin=-1;
            for(int x=0;x<=width;x++)
            {
                if(x<width && cells[row*width+x]!=0)
                {
                    if(begin<0) begin=x;
                }
                else if(begin>=0)
                {
                    ground.Add(new(Corner(begin,row),Corner(x,row+1)));
                    begin=-1;
                }
            }
            for(int d=0;d<4;d++)
            {
                bool vertical=(d&1)==0;
                int axis=row+(d<2?1:0);
                for(int j=0;j<=width;j++)
                {
                    int id=j==width?-1:cells[vertical?j*width+row:row*width+j]-1;
                    if(id>=0 && (links[id]&(1<<d))==0)
                    {
                        if(begin<0) begin=j;
                    }
                    else if(begin>=0)
                    {
                        edges.Add(vertical?new(Corner(axis,begin),Corner(axis,j)):
                            new(Corner(begin,axis),Corner(j,axis)));
                        begin=-1;
                    }
                }
            }
        }
        if(debug)
        {
            int stride=(int)MathF.Ceiling(1.7f/size);
            for(int z=radius%stride;z<width;z+=stride)
            for(int x=radius%stride;x<width;x+=stride)
            {
                int id=cells[z*width+x]-1;
                if(id>=0) (links[id]==15?floors:walls).Add(new((west+x)*size,(north+z)*size));
            }
        }
        return new(p,west,north,width,cells,[..ground],[..edges],[..floors],[..walls],debug);
    }
}
