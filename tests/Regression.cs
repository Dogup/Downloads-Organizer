using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
class Regression {
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)Environment.ExitCode=1;}
 static void Main(){
 try {
  string temp=Path.GetFullPath(@"tests\reg-"+Guid.NewGuid().ToString("N"));
  string root=Directory.CreateDirectory(Path.Combine(temp,"Downloads")).FullName;
  string state=Directory.CreateDirectory(Path.Combine(temp,"state")).FullName;
  string icons=Path.GetFullPath(@"base\icons");
  string other=Path.Combine(root,"Other");
  string csv=Path.Combine(state,"move-log.csv");
  string legacy="Time,Operation,Status,Source,Destination,FileID\r\n";
  File.WriteAllText(csv,legacy,new UTF8Encoding(true));
  using(var o=new Organizer(root,state,icons,TimeSpan.Zero)){
   o.Scan(DateTime.UtcNow,()=>false);
   string cfg=Path.Combine(root,@"Images\desktop.ini");
   File.AppendAllText(cfg,"LocalizedResourceName=Özel isim\r\n",Encoding.Unicode);
   Check(ExplorerSizeLabel.TryUpdate(root,icons,"Images","1 GB")&&File.ReadAllText(cfg).Contains("Özel isim"),"custom label preserved");
   string child=Path.Combine(other,@"Programs\test.exe");
   File.WriteAllBytes(child,new byte[2560000]);
   var size=CategorySize.Measure(root,"Other",CancellationToken.None);
   Check(size.Bytes==2560000&&size.Display=="2.6 MB","recursive size + English");
   string src=Path.Combine(other,"test.exe");
   File.WriteAllText(src,"abc");
   var files=Catalog.Read(root,"Other",CancellationToken.None);
   Check(files.Count==2&&files.All(f=>f.Type==".exe"),"catalog includes nested file types");
   var e=files.Single(x=>x.Key!=null);
   Check(!o.SortOther(e)&&File.Exists(src),"manual collision");
   File.Delete(child);
   File.WriteAllText(src+".aria2","control");
   Check(!o.SortOther(e),"companion added during preview");
   File.Delete(src+".aria2");
   Check(o.SortOther(e),"manual sort");
   Check(File.ReadAllLines(csv).Length==3&&File.ReadAllLines(csv)[0].EndsWith("FileStamp")&&
    File.ReadAllText(Directory.GetFiles(state,"*.bak").Single())==legacy,"upgrade backup");
   var history=o.Scan(DateTime.UtcNow,()=>false).History.Single();
   var j=new MoveJournal(csv);j.Load();
   Check(j.Recent.Length==1&&j.Recent[0].Stamp.Length>0,"journal reload");
   j.Append(Guid.NewGuid().ToString("N"),"Undo started",history.Path,history.Source,history.FileKey,history.Stamp);
   File.Move(history.Path,history.Source);
   j=new MoveJournal(csv);j.Recover(root);
   Check(j.Recent.Length==0&&!j.HasPending,"recover interrupted undo");
   Check(j.ProtectionCount(root)==0,"other undo no protected slot");
   string media=Path.Combine(root,"clip.mp4");
   File.WriteAllText(media,"abc");
   string id;WindowsFiles.TryIdentity(media,out id);
   string dest=Path.Combine(root,@"Videos\clip.mp4");
   j.Append(Guid.NewGuid().ToString("N"),"Prepared",media,dest,id);
   File.Move(media,dest);
   j=new MoveJournal(csv);j.Recover(root);
   Check(j.Recent.Length==1&&!j.HasPending,"recover interrupted move");
   Check(!Routes.ValidMove(root,media,Path.Combine(other,@"owned\clip.mp4")),"invalid subdirectory");
  }
 }catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
 }
}
