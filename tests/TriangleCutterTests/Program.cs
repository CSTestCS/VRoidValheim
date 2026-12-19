using System; using System.Collections.Generic; using System.Diagnostics; using UnityEngine; using VRoidValheim;

static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x-o.x)*(b.y-o.y)-(a.y-o.y)*(b.x-o.x);

void Run(string name, int W, Func<int,int,bool> solid, int gridTris)
{
    var px = new Color32[W*W];
    for (int y=0;y<W;y++) for (int x=0;x<W;x++) px[y*W+x] = new Color32(0,0,0,(byte)(solid(x,y)?255:0));
    // grid of triangles covering the UV square
    var uvs = new List<Vector2>(); var idx = new List<int>();
    int g = gridTris;
    for (int j=0;j<=g;j++) for (int i=0;i<=g;i++) uvs.Add(new Vector2((float)i/g,(float)j/g));
    for (int j=0;j<g;j++) for (int i=0;i<g;i++){ int a=j*(g+1)+i,b=a+1,c=a+g+1,d=c+1; idx.AddRange(new[]{a,c,b, b,c,d}); }
    var uvArr = uvs.ToArray(); var virt = new List<VirtualVertex>();
    var sw = Stopwatch.StartNew();
    var outIdx = TriangleCutter.CutAll(idx, uvArr, px, W, W, 0.5f, 1f, uvArr.Length, virt);
    sw.Stop();
    Vector2 UV(int v) => v < uvArr.Length ? uvArr[v] : virt[v-uvArr.Length].Uv;
    // winding check: input triangles have negative cross (a,c,b order) -> all outputs must match
    int badWinding=0;
    for (int t=0;t<outIdx.Count;t+=3) if (Cross(UV(outIdx[t]),UV(outIdx[t+1]),UV(outIdx[t+2])) >= 0) badWinding++;
    // virtual vertex weights must reproduce their uv
    double maxErr=0;
    foreach (var vv in virt){ var p = uvArr[vv.A]*vv.WA + uvArr[vv.B]*vv.WB + uvArr[vv.C]*vv.WC; maxErr=Math.Max(maxErr,(p-vv.Uv).magnitude);}
    // coverage: rasterize kept triangles at texel centres and compare with the mask
    var covered = new bool[W*W];
    for (int t=0;t<outIdx.Count;t+=3){
        Vector2 a=UV(outIdx[t]),b=UV(outIdx[t+1]),c=UV(outIdx[t+2]);
        int x0=(int)Math.Floor(Math.Min(a.x,Math.Min(b.x,c.x))*W), x1=(int)Math.Ceiling(Math.Max(a.x,Math.Max(b.x,c.x))*W);
        int y0=(int)Math.Floor(Math.Min(a.y,Math.Min(b.y,c.y))*W), y1=(int)Math.Ceiling(Math.Max(a.y,Math.Max(b.y,c.y))*W);
        for (int y=Math.Max(0,y0);y<Math.Min(W,y1);y++) for (int x=Math.Max(0,x0);x<Math.Min(W,x1);x++){
            var p=new Vector2((x+0.5f)/W,(y+0.5f)/W); float d1=Cross(a,b,p),d2=Cross(b,c,p),d3=Cross(c,a,p);
            if ((d1<=0&&d2<=0&&d3<=0)||(d1>=0&&d2>=0&&d3>=0)) covered[y*W+x]=true; }
    }
    int falsePos=0,falseNeg=0,solidCount=0, boundaryFp=0;
    bool S(int x,int y)=> x>=0&&y>=0&&x<W&&y<W&&solid(x,y);
    for (int y=0;y<W;y++) for (int x=0;x<W;x++){ bool s=solid(x,y); if(s)solidCount++;
        if (covered[y*W+x]&&!s){ falsePos++; if (S(x+1,y)||S(x-1,y)||S(x,y+1)||S(x,y-1)) boundaryFp++; }
        if (!covered[y*W+x]&&s) falseNeg++; }
    Console.WriteLine($"{name}: in {idx.Count/3} tris -> out {outIdx.Count/3} tris, {virt.Count} new verts, {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"   transparent texels drawn: {falsePos} ({100.0*falsePos/(W*W-solidCount):0.00}% of transparent, {boundaryFp} of them right at an edge), solid texels missing: {falseNeg} ({100.0*falseNeg/Math.Max(1,solidCount):0.00}%), bad winding: {badWinding}, max weight error {maxErr:E1}");
}

Run("circle 64px, 2 tris", 64, (x,y)=> (x-31.5)*(x-31.5)+(y-31.5)*(y-31.5) < 400, 1);
Run("lace 1024px, 32x32 grid", 1024, (x,y)=> ((x/9 + y/13) % 3 != 0) && Math.Sin(x*0.05)*Math.Cos(y*0.07) > -0.3, 32);
Run("lace trim band 1024px (realistic)", 1024, (x,y)=> y < 900 || (y < 990 && ((x/9 + y/13) % 3 != 0) && Math.Sin(x*0.05)*Math.Cos(y*0.07) > -0.3), 32);
Run("eyelash strip 1024x1024", 1024, (x,y)=> y > 400 && y < 400 + 60 - Math.Abs((x % 128) - 64), 16);
Run("hair-tip strands 1024px, 64x64 grid", 1024, (x,y)=> (x % 24) < 18 - (y % 256)/16, 64);
