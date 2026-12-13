using System;
using System.IO;
using System.Linq;
class Slots {
 static string root,state;
 static Organizer Open(){return new Organizer(root,state,Path.GetFullPath(@"base\icons"),TimeSpan.Zero);}
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)throw new Exception(name);}
 static void Init(){
  string t=Path.GetFullPath(@"tests\slots-"+Guid.NewGuid().ToString("N"));
  root=Directory.CreateDirectory(Path.Combine(t,"Downloads")).FullName;
  state=Directory.CreateDirectory(Path.Combine(t,"state")).FullName;
  for(int i=0;i<12;i++){
   string p=Path.Combine(root,i+".pdf");
   File.WriteAllText(p,"synthetic data");
   File.SetCreationTimeUtc(p,DateTime.UtcNow.AddMinutes(-i-1));
  }
 }
 static ScanResult Scan(Organizer o){return o.Scan(DateTime.UtcNow,()=>false);}
 static MovedItem[] RestoreFour(Organizer o){
  var h=Scan(o).History;
  for(int i=0;i<4;i++)if(!o.Undo(h[i]))throw new Exception("cannot prepare");
  return h;
 }
 static void Main(){
 try{
  Init();
  using(var o=Open()){
   var h=RestoreFour(o);
   string renamed=Path.Combine(root,"renamed.pdf");
   File.Move(h[0].Source,renamed);
   Check(!o.Undo(h[4]),"rename preserves four-slot limit before scan");
   using(var busy=File.Open(h[1].Source,FileMode.Open,FileAccess.Read,FileShare.None))
    Check(!o.Undo(h[4]),"busy item kept");
   File.Delete(h[2].Source);
   File.WriteAllText(h[2].Source,"unrelated replacement");
   Check(o.Undo(h[4]),"deleted identity releases slot even if path reused");
   Check(!o.Undo(h[5]),"four active again");
   File.Move(h[3].Source,Path.Combine(state,"elsewhere.pdf"));
   Check(o.Undo(h[5]),"manual move out releases slot");
   Check(Scan(o).Recent.Count(x=>x.Protected)==4,"exactly four protected");
  }
  Init();
  using(var o=Open()){
   var h=RestoreFour(o);
   for(int i=0;i<4;i++)File.Delete(h[i].Source);
   Check(o.Undo(h[4]),"original four-delete reproduction");
   File.Delete(h[4].Source);
  }
  using(var o=Open()){
   var first=Scan(o).History.First();
   Check(o.Undo(first),"deleted slots freed on restart");
  }
 }catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
 }
}
