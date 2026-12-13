using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
class Retry {
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sec,uint mode,uint flags,IntPtr template);
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)throw new Exception(name);}
 static T Field<T>(object m,string s){return (T)m.GetType().GetField(s,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(m);}
 static void Refresh(CategorySizeMonitor m){
  var watch=Stopwatch.StartNew();
  m.Refresh();
  if(!SpinWait.SpinUntil(()=>Field<object>(m,"active")==null,45000))throw new TimeoutException("Size worker did not finish within 45 seconds.");
  if(watch.ElapsedMilliseconds>1000)Console.WriteLine("Size worker took "+watch.ElapsedMilliseconds+" ms");
 }
 static void Main(){
 try{
  string temp=Path.GetFullPath(@"tests\retry-"+Guid.NewGuid().ToString("N"));
  string root=Directory.CreateDirectory(Path.Combine(temp,"Downloads")).FullName;
  string state=Directory.CreateDirectory(Path.Combine(temp,"state")).FullName;
  string dir=Directory.CreateDirectory(Path.Combine(root,@"Documents\child")).FullName;
  File.WriteAllBytes(Path.Combine(dir,"a.txt"),new byte[2500000]);
  string other=Directory.CreateDirectory(Path.Combine(root,@"Images\child")).FullName;
  File.WriteAllBytes(Path.Combine(other,"a.png"),new byte[1200]);
  using(var o=new Organizer(root,state,Path.GetFullPath(@"base\icons"),TimeSpan.Zero))
  using(var m=new CategorySizeMonitor(o,(i,s)=>{if(i<2)Console.WriteLine(i+" "+s);})){
   CategorySize.Measure(root,"Documents",CancellationToken.None);
   CategorySize.Measure(root,"Images",CancellationToken.None);
   o.Scan(DateTime.UtcNow,()=>false);
   Thread.Sleep(1500);
   long[] retries=Field<long[]>(m,"retryAt");
   int[] delays=Field<int[]>(m,"measureDelay");
   long version=o.CategoryChangedAt(0);
   using(var a=CreateFileW(dir,0x80000000,0,IntPtr.Zero,3,0x02000000,IntPtr.Zero))
   using(var b=CreateFileW(other,0x80000000,0,IntPtr.Zero,3,0x02000000,IntPtr.Zero)){
    Check(!a.IsInvalid&&!b.IsInvalid,"two exclusive locks");
    Refresh(m); Thread.Sleep(300);
    Thread.Sleep(1500);Refresh(m);Thread.Sleep(500); version=o.CategoryChangedAt(0);
    Check(m.Text(0)=="≥ 0 B"&&m.Text(1)=="≥ 0 B"&&delays[0]==30&&delays[1]==30,"incomplete scheduled");
    long due=retries[0];Refresh(m);
    Check(retries[0]==due&&retries[2]==0,"no early rescan or healthy retry");
    foreach(int expected in new[]{60,120,240,300,300}){
     retries[1]=1;Refresh(m);Check(delays[1]==expected,"backoff "+expected);
    }
   }
   File.WriteAllBytes(Path.Combine(other,"b.png"),new byte[1100]);
   Thread.Sleep(1500); Refresh(m);Thread.Sleep(1500);Refresh(m);
   Check(m.Text(1)=="2.3 KB"&&retries[1]==0,"new event bypasses delay");
   Check(version==o.CategoryChangedAt(0)&&m.Text(0)=="≥ 0 B","no watcher event on unlock");
   var elapsed=Stopwatch.StartNew();
   while(m.Text(0)!="2.5 MB"&&elapsed.ElapsedMilliseconds<35000){Thread.Sleep(500);Refresh(m);}
   Check(version==o.CategoryChangedAt(0)&&m.Text(0)=="2.5 MB"&&retries[0]==0&&delays[0]==0,"30s recovery without new event");
   Check(File.ReadAllText(Path.Combine(root,@"Documents\desktop.ini")).Contains("Documents · 2.5 MB"),"Explorer label repaired");
  }
 }catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
 }
}



