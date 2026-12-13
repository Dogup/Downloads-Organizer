using System;
using System.IO;
using System.Threading;
using System.Linq;
class Undo {
 static string root,state;
 static Organizer New(){return new Organizer(root,state,Path.GetFullPath(@"base\icons"),TimeSpan.Zero);}
 static string P(string name){return Path.Combine(root,name);}
 static void Add(string name,int age=10){
  File.WriteAllText(P(name),"test"+age);
  File.SetCreationTimeUtc(P(name),DateTime.UtcNow.AddMinutes(-age));
 }
 static ScanResult Scan(Organizer o){Thread.Sleep(120);return o.Scan(DateTime.UtcNow,()=>false);}
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)Environment.ExitCode=1;}
 static void Main(){
 try {
  string temp=Path.GetFullPath(@"tests\undo-"+Guid.NewGuid().ToString("N"));
  root=Directory.CreateDirectory(Path.Combine(temp,"Downloads")).FullName;
  state=Directory.CreateDirectory(Path.Combine(temp,"state")).FullName;
  Add("mod.onnx");for(int i=1;i<=5;i++)Add(i+".txt",i);
  using(var o=New()){
   var b=Scan(o);var m=b.History.Single();
   Check(b.Recent[0].Next && b.Recent[0].Path.EndsWith("5.txt"),"preview");
   Check(WindowsFiles.IsCurrentMove(root,m),"nested history");
   Add("mod.onnx",11);
   Check(!o.Undo(m)&&File.ReadAllText(P("mod.onnx"))=="test11","collision");
   File.Delete(P("mod.onnx"));
   Check(o.Undo(m)&&File.Exists(P("mod.onnx"))&&!o.Undo(m),"once");
   Scan(o);
  }
  using(var o=New()){
   var b=Scan(o);Check(b.Recent.Single(x=>x.Path.EndsWith(".onnx")).Protected,"restart");
   Check(b.History.All(x=>x.Name!="mod.onnx"),"removed from log view");
   for(int i=0;i<7;i++){Add("extra"+i+".txt");Scan(o);}
   Check(File.Exists(P("mod.onnx"))&&Scan(o).Recent.Length==5,"protected slot");
   var m=Scan(o).History.First();
   File.AppendAllText(m.Path,"changed");
   Check(!o.Undo(m),"changed file");
   Add(@"Other\old.json");
   var f=Catalog.Read(root,"Other",CancellationToken.None).Single(x=>x.Name=="old.json");
   Check(o.SortOther(f)&&!File.Exists(f.Path),"sort");
   var sorted=Scan(o).History.First();
   Check(o.Undo(sorted)&&File.Exists(f.Path),"undo sort");
   Check(!Routes.ValidMove(root,P("..\\oops"),sorted.Path),"escape");
  }
 }catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
 }
}
