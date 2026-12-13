using System;
using System.IO;
using System.Threading;
using System.Linq;
class Edges {
 static string root,state;
 static Organizer New(double seconds=0){return new Organizer(root,state,Path.GetFullPath(@"base\icons"),TimeSpan.FromSeconds(seconds));}
 static string P(string name){return Path.Combine(root,name);}
 static void Init(){
  string temp=Path.GetFullPath(@"tests\edges-"+Guid.NewGuid().ToString("N"));
  root=Directory.CreateDirectory(Path.Combine(temp,"Downloads")).FullName;
  state=Directory.CreateDirectory(Path.Combine(temp,"state")).FullName;
 }
 static void Fill(int n=5){for(int i=0;i<n;i++){string path=P(i+".txt");File.WriteAllText(path,"ok");File.SetCreationTimeUtc(path,DateTime.UtcNow.AddMinutes(-i-1));}}
 static ScanResult Scan(Organizer o){Thread.Sleep(120);return o.Scan(DateTime.UtcNow,()=>false);}
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)Environment.ExitCode=1;}
 static void Main(){
 try {
  Init();Fill(11);
  using(var o=New())Scan(o);
  using(var o=New(5)){
   var items=Scan(o).History;
   for(int i=0;i<4;i++){Check(o.Undo(items[i]),"quick "+i);Scan(o);}
   Check(!o.Undo(items[4]),"preserve one free slot");
  }
  Init();Fill();
  var folder=Directory.CreateDirectory(P("old"));File.WriteAllText(P(@"old\ok"),"ok");
  Directory.SetCreationTimeUtc(folder.FullName,DateTime.UtcNow.AddDays(-1));
  using(var o=New()){
    var m=Scan(o).History.Single();
    try {Check(o.Undo(m)&&File.Exists(P(@"old\ok")),"folder undo");}catch(IOException err){Check(false,err.Message);}
  }
  Init();Fill();string name=new string('l',247)+".zip";
  string file=WindowsFiles.ExtendedPath(P(name));File.WriteAllText(file,"ok");File.SetCreationTimeUtc(file,DateTime.UtcNow.AddDays(-2));
  using(var o=New()){Check(Scan(o).Moved==1,"long filename");}
  Init();Fill(6);
  using(var o=New()){
   var b=o.Scan(DateTime.UtcNow,()=>false,()=>false);Check(b.Moved==0,"pause");
   Scan(o);Scan(o);Scan(o);
   Check(!o.ScanDue,"idle");
   File.WriteAllText(P("in.mp4.crdownload"),"part");
   Thread.Sleep(150);Check(o.ScanDue,"wakes on event");
   var s=Scan(o);Check(s.Reasons.Any(x=>x.Contains("crdownload"))&&File.Exists(P("in.mp4.crdownload")),"partial");
   File.Move(P("in.mp4.crdownload"),P("in.mp4"));Check(Scan(o).Recent.Last().Path.EndsWith("in.mp4"),"completed newest");
  }
 }catch(Exception error){Console.WriteLine(error);Environment.ExitCode=1;}
 }
}
