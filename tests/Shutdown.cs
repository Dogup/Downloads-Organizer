using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
class Shutdown {
 static void Check(bool ok,string name){Console.WriteLine((ok?"OK ":"FAIL ")+name);if(!ok)throw new Exception(name);}
 static void Main(string[] args){
 try {
  if(args.Length==1){
   Thread.Sleep(1400);
   using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,args[0])){
    if(!signal.WaitOne(20000)){Environment.ExitCode=2;return;}
    Thread.Sleep(10000);
   }
   return;
  }
  string exe=Assembly.GetExecutingAssembly().Location;
  var installer=Assembly.Load(File.ReadAllBytes(@"pack\Setup.exe")).GetType("Installer");
  var wait=installer.GetMethod("WaitForShutdown",BindingFlags.Static|BindingFlags.NonPublic);
  string channel=@"Local\IDD-test-"+Guid.NewGuid().ToString("N");
  using(var child=Process.Start(new ProcessStartInfo(exe,channel){UseShellExecute=false,CreateNoWindow=true})){
   try{wait.Invoke(null,new object[]{child,channel,250});throw new Exception("timeout missing");}
   catch(TargetInvocationException e){Check(e.InnerException is IOException && !child.HasExited,"timeout leaves process alive");}
   var clock=Stopwatch.StartNew();
   wait.Invoke(null,new object[]{child,channel,60000});
   Check(child.ExitCode==0 && clock.ElapsedMilliseconds>9000,"late listener and slow graceful exit "+clock.ElapsedMilliseconds+"ms");
  }
 }catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
 }
}
