using System;
using System.IO;
using System.Linq;
using System.Threading;
class Rules {
 static string root, state;
 static Organizer New(){return new Organizer(root,state,Path.GetFullPath(@"base\icons"),TimeSpan.Zero);}
 static string P(string name){return Path.Combine(root,name);}
 static void Reset(){
  string temp=Path.GetFullPath(@"tests\case-"+Guid.NewGuid().ToString("N"));
  root=Directory.CreateDirectory(Path.Combine(temp,"Downloads")).FullName;
  state=Directory.CreateDirectory(Path.Combine(temp,"state")).FullName;
 }
 static void Add(string name,int age=10){
  File.WriteAllText(P(name),"test"+age);
  File.SetCreationTimeUtc(P(name),DateTime.UtcNow.AddMinutes(-age));
 }
 static void Fill(){for(int i=1;i<=5;i++) Add(i+".pdf",i);}
 static ScanResult Scan(Organizer o){Thread.Sleep(100);return o.Scan(DateTime.UtcNow,()=>false);}
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)Environment.ExitCode=1;}
 static void Main(){
  Reset();Add("game.zip");Add("game.zip.aria2");Fill();
  using(var o=New()){
   var batch=Scan(o);Check(File.Exists(P("game.zip"))&&batch.Pending>0,"incomplete ZIP retained");
   File.Delete(P("game.zip.aria2"));Scan(o);
   Check(File.Exists(P(@"Archives\game.zip")),"ZIP released");
  }
  Reset();Fill();
  using(var o=New()){
   Scan(o);File.Move(P("5.pdf"),P("named.pdf"));Scan(o);Add("6.txt");Scan(o);
   Check(File.Exists(P(@"Documents\named.pdf")),"rename keeps position");
  }
  Reset();Fill();Add("app.exe");Add("mod.gguf");Add("a.glb");Add("a.json");Add("file.zz");
  using(var o=New()){
   Scan(o);
   foreach(var dest in new[]{@"Programs\app.exe",@"AI Models\mod.gguf",@"3D Models\a.glb",@"Configuration\a.json",@"Miscellaneous\file.zz"})
     Check(File.Exists(P(@"Other\"+dest)),dest);
  }
 }
}
