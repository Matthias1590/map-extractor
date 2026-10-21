using System.Numerics;
using System.Text.Json;
using ValorantMapExtractor;
using SharpGLTF.Schema2;

var tests=new (string Name,Action Run)[]{
    ("Coordinate units, orientation and nested transforms",Transforms),
    ("Triangle winding under reflected transforms",Winding),
    ("Cooked triangle indices come from the physics payload",Cooked),
    ("Truncated and corrupt cooked payloads fail",InvalidCooked),
    ("Box surfaces face outward",Boxes),
    ("Reflected convex hull keeps original outward faces",Convexes),
    ("Capsule includes both cylinder equators",Capsules),
    ("GLB loads in SharpGLTF with shared mesh instances",RoundTrip)
};
int failures=0;
foreach(var (name,test) in tests)
{
    try{test();Console.WriteLine("PASS "+name);}catch(Exception e){failures++;Console.Error.WriteLine("FAIL "+name+": "+e);}
}
Console.WriteLine($"{tests.Length-failures}/{tests.Length} passed.");return failures==0?0:1;
static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
static void Near(Vector3 a,Vector3 b){Check(Vector3.Distance(a,b)<.0001f,$"{a} != {b}");}
static void Transforms()
{
    Near(Coordinates.Position(new(100,200,300)),new(1,3,2));
    var child=Matrix4x4.CreateScale(2,3,4)*Matrix4x4.CreateRotationZ(.4f)*Matrix4x4.CreateTranslation(50,20,30);
    var parent=Matrix4x4.CreateRotationY(.9f)*Matrix4x4.CreateTranslation(1000,2000,-300);
    var p=new Vector3(11,23,37);
    Near(Coordinates.Position(Vector3.Transform(Vector3.Transform(p,child),parent)),Vector3.Transform(Coordinates.Position(p),Coordinates.ToGltf(child*parent)));
}
static void Winding()
{
    var input=new Geometry([Vector3.Zero,new(100,0,0),new(0,100,0)],[0,1,2]);
    foreach(var scale in new[]{1f,-1f})
    {
        var g=Coordinates.Convert(input,Matrix4x4.CreateScale(scale,1,1));
        var normal=Vector3.Cross(g.Positions[g.Indices[1]]-g.Positions[g.Indices[0]],g.Positions[g.Indices[2]]-g.Positions[g.Indices[0]]);
        Check(Vector3.Dot(normal,Vector3.UnitY)>.9f,"Reflected winding incorrect.");
    }
    var ue=new Geometry(input.Positions,[0,2,1]);
    var rendered=Coordinates.Convert(ue,Matrix4x4.Identity,sourceClockwise:true);
    var renderNormal=Vector3.Cross(rendered.Positions[rendered.Indices[1]]-rendered.Positions[0],rendered.Positions[rendered.Indices[2]]-rendered.Positions[0]);
    Check(Vector3.Dot(renderNormal,Vector3.UnitY)>.9f,"Unreal render winding disagrees with transformed vertex normal.");
}
static byte[] Fixture(bool large=false)
{
    using var memory=new MemoryStream();using var w=new BinaryWriter(memory);
    w.Write(4);w.Write(0);w.Write(1);w.Write(1);w.Write(0);w.Write((byte)11);
    w.Write(0);w.Write(0);w.Write((byte)11);w.Write(1);w.Write(3);
    foreach(var p in new[]{Vector3.Zero,new Vector3(100,0,0),new Vector3(0,100,0)}){w.Write(p.X);w.Write(p.Y);w.Write(p.Z);}
    w.Write(large?1:0);w.Write(1);
    foreach(var index in new[]{2,0,1}){if(large)w.Write(index);else w.Write((ushort)index);}
    foreach(var value in new float[]{0,0,0,100,100,0})w.Write(value);
    for(int i=0;i<9;i++)w.Write(0); // BVH nodes, face bounds, materials, face/vertex maps, UV data, remap.
    return memory.ToArray();
}
static void Cooked()
{
    foreach(var large in new[]{false,true})
    {
        var mesh=CookedCollision.Read(Fixture(large)).Single();
        Check(mesh.Indices.SequenceEqual(new[]{2,0,1}),"Cooked topology changed.");Near(mesh.Positions[1],new(100,0,0));
    }
}
static void InvalidCooked()
{
    var data=Fixture();
    foreach(var length in new[]{0,3,20,50,data.Length-1})Reject(data[..length]);
    var precision=(byte[])data.Clone();precision[0]=8;Reject(precision);
    var badIndex=(byte[])data.Clone();badIndex[82]=99;Reject(badIndex);
    Reject([..data,42]);
    static void Reject(byte[] bytes){try{CookedCollision.Read(bytes);}catch{return;}throw new Exception("Invalid input accepted.");}
}
static void Boxes()
{
    var box=CollisionGeometry.Box(new(10,20,30)).Geometry;
    for(int i=0;i<box.Indices.Length;i+=3)
    {
        var a=box.Positions[box.Indices[i]];var b=box.Positions[box.Indices[i+1]];var c=box.Positions[box.Indices[i+2]];
        Check(Vector3.Dot((a+b+c)/3,Vector3.Cross(b-a,c-a))>0,"Box winding inward.");
    }
}
static void Capsules()
{
    var g=CollisionGeometry.Capsule(20,80,Matrix4x4.Identity).Geometry;g.Validate();
    foreach(var z in new[]{-40f,40f})Check(g.Positions.Any(p=>Math.Abs(p.Z-z)<.001f&&Math.Abs(new Vector2(p.X,p.Y).Length()-20)<.001f),"Cylinder equator missing.");
    Check(Math.Abs(g.Positions.Min(p=>p.Z)+60)<.001f&&Math.Abs(g.Positions.Max(p=>p.Z)-60)<.001f,"Capsule bounds incorrect.");
}
static void Convexes()
{
    var original=CollisionGeometry.Box(new(10,20,30)).Geometry;
    var reflected=new Geometry(original.Positions.Select(p=>new Vector3(-p.X,p.Y,p.Z)).ToArray(),original.Indices);
    var fixedHull=CollisionGeometry.OrientConvex(reflected);
    Check(fixedHull.Positions.SequenceEqual(reflected.Positions),"Convex vertices changed.");
    for(int i=0;i<fixedHull.Indices.Length;i+=3)
    {
        Check(fixedHull.Indices.Skip(i).Take(3).Order().SequenceEqual(original.Indices.Skip(i).Take(3).Order()),"Original face changed.");
        var a=fixedHull.Positions[fixedHull.Indices[i]];var b=fixedHull.Positions[fixedHull.Indices[i+1]];var c=fixedHull.Positions[fixedHull.Indices[i+2]];
        Check(Vector3.Dot(a,Vector3.Cross(b-a,c-a))>0,"Convex face points inward.");
    }
}
static void RoundTrip()
{
    var path=Path.Combine(Path.GetTempPath(),"valorant-extractor-test-"+Guid.NewGuid().ToString("N")+".glb");
    try
    {
        using var writer=new GlbWriter();var g=Coordinates.Convert(CollisionGeometry.Box(new(50)).Geometry,Matrix4x4.Identity);
        var mesh=writer.AddMesh("box",g);writer.AddNode("a",mesh,Matrix4x4.Identity);writer.AddNode("b",mesh,Matrix4x4.CreateTranslation(3,4,5));writer.Save(path,new{synthetic=true});
        var model=ModelRoot.Load(path,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Strict});
        Check(model.LogicalMeshes.Count==1&&model.LogicalNodes.Count==2,"Instance sharing lost.");
        Near(model.LogicalNodes[1].WorldMatrix.Translation,new(3,4,5));
        Check(model.LogicalMeshes[0].Primitives[0].GetTriangleIndices().Count()==12,"Triangle topology lost.");
    }
    finally{if(File.Exists(path))File.Delete(path);}
}
