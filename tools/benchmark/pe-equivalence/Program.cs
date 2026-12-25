using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

// Compara IL, recursos e metadados, normalizando GUIDs e revisões do Source Link.
if (args.Length != 4) throw new ArgumentException("Informe dois diretórios e as duas revisões Git.");
var revisions = new[] { args[2], args[3] };
(byte[] metadata, string bodies, byte[] resources) Read(string path) {
 using var f=File.OpenRead(path); using var pe=new PEReader(f);
 var md=pe.GetMetadataReader(); var raw=pe.GetMetadata().GetContent().ToArray();
 foreach(var revision in revisions) {
  var needle=Encoding.UTF8.GetBytes(revision); var at=raw.AsSpan().IndexOf(needle);
  if(at>=0)Array.Clear(raw,at,needle.Length);
 }
 using var r=new BinaryReader(new MemoryStream(raw));
 r.ReadUInt32();r.ReadUInt16();r.ReadUInt16();r.ReadUInt32();int length=r.ReadInt32();r.ReadBytes(length);
 r.ReadUInt16();int count=r.ReadUInt16();
 for(int i=0;i<count;i++){
  int offset=r.ReadInt32(),size=r.ReadInt32();var name=new List<byte>();byte c;
  while((c=r.ReadByte())!=0)name.Add(c);
  while(r.BaseStream.Position%4!=0)r.ReadByte();
  if(Encoding.ASCII.GetString(name.ToArray())=="#GUID")Array.Clear(raw,offset,size);
 }
 var bodies=new List<object>();
 foreach(var handle in md.MethodDefinitions){
  var method=md.GetMethodDefinition(handle);int rva=method.RelativeVirtualAddress;
  if(rva==0){bodies.Add(new { token=MetadataTokens.GetToken(handle), body="" });continue;}
  var b=pe.GetMethodBody(rva);
  bodies.Add(new { token=MetadataTokens.GetToken(handle), il=Convert.ToHexString(b.GetILBytes()!),
    b.MaxStack,b.LocalVariablesInitialized,locals=MetadataTokens.GetToken(b.LocalSignature),
    regions=b.ExceptionRegions.Select(e=>new {kind=(int)e.Kind,e.TryOffset,e.TryLength,e.HandlerOffset,e.HandlerLength,
       type=MetadataTokens.GetToken(e.CatchType),e.FilterOffset}).ToArray() });
 }
 var dir=pe.PEHeaders.CorHeader!.ResourcesDirectory;
 var resources=dir.Size==0?Array.Empty<byte>():pe.GetSectionData(dir.RelativeVirtualAddress).GetContent(0,dir.Size).ToArray();
 return (raw,JsonSerializer.Serialize(bodies),resources);
}
foreach(var name in new[]{"Api","Application","Domain","Infrastructure"}){
 var a=Read(Path.Combine(args[0],"ServicoPalavra."+name+".dll"));
 var b=Read(Path.Combine(args[1],"ServicoPalavra."+name+".dll"));
 var result = new {assembly=name,metadata_equal=a.metadata.SequenceEqual(b.metadata),
  method_bodies_equal=a.bodies==b.bodies,resources_equal=a.resources.SequenceEqual(b.resources)};
 Console.WriteLine(JsonSerializer.Serialize(result));
 if (!result.metadata_equal || !result.method_bodies_equal || !result.resources_equal) Environment.ExitCode=1;
}
