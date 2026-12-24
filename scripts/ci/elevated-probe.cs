// Temporary experiment: which keyboard routes reach a medium-integrity process while an elevated window is in front?
using System; using System.Diagnostics; using System.IO; using System.Runtime.InteropServices; using System.Threading; using System.Windows.Forms;
class P {
 [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr h,int id,uint m,uint vk);
 delegate IntPtr HP(int c,IntPtr w,IntPtr l);
 [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int id,HP f,IntPtr mod,uint t);
 [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h,int c,IntPtr w,IntPtr l);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
 [DllImport("user32.dll")] static extern void keybd_event(byte vk,byte sc,uint f,UIntPtr x);
 [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
 [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
 [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr p,uint a,out IntPtr t);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool DuplicateTokenEx(IntPtr t,uint a,IntPtr s,int i,int ty,out IntPtr n);
 [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool ConvertStringSidToSid(string s,out IntPtr sid);
 [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr s);
 [StructLayout(LayoutKind.Sequential)] struct TML{public IntPtr Sid;public uint Attr;}
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool SetTokenInformation(IntPtr t,int c,ref TML i,int l);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool GetTokenInformation(IntPtr t,int c,IntPtr b,int l,out int r);
 [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr s,int n);
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct SI{public int cb;public string a,desk,title;public int x,y,xs,ys,xc,yc,fa,fl;public short sw,cr;public IntPtr r2,i,o,e;}
 [StructLayout(LayoutKind.Sequential)] struct PI{public IntPtr p,t;public int pid,tid;}
 [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool CreateProcessAsUser(IntPtr t,string app,string cmd,IntPtr a,IntPtr b,bool inh,uint fl,IntPtr env,string dir,ref SI si,out PI pi);
 static string IL(){IntPtr t;OpenProcessToken(GetCurrentProcess(),8,out t);int r;IntPtr b=Marshal.AllocHGlobal(256);GetTokenInformation(t,25,b,256,out r);return "0x"+Marshal.ReadInt32(GetSidSubAuthority(Marshal.ReadIntPtr(b),0)).ToString("X");}
 static string ILof(int pid){try{IntPtr t;if(!OpenProcessToken(Process.GetProcessById(pid).Handle,8,out t))return "refused";int r;IntPtr b=Marshal.AllocHGlobal(256);GetTokenInformation(t,25,b,256,out r);return "0x"+Marshal.ReadInt32(GetSidSubAuthority(Marshal.ReadIntPtr(b),0)).ToString("X");}catch(Exception e){return e.Message;}}
 static string log; static void L(string s){lock(typeof(P)) File.AppendAllText(log,DateTime.Now.ToString("HH:mm:ss.fff ")+s+"\r\n");}
 class W:NativeWindow{public W(){CreateHandle(new CreateParams{Parent=new IntPtr(-3)});} protected override void WndProc(ref Message m){if(m.Msg==0x312)L("  listener WM_HOTKEY id "+m.WParam);base.WndProc(ref m);}}
 static HP hp;
 static void Main(string[] a){
  log=a[1];
  if(a[0]=="listen"){ L("listener integrity "+IL()); var w=new W();
   L("register PrtScn "+RegisterHotKey(w.Handle,1,0x4000,0x2C)+" F23 "+RegisterHotKey(w.Handle,2,0x4000,0x86));
   if(a[2]=="hook"){hp=(c,wp,lp)=>{int vk=Marshal.ReadInt32(lp);if(c>=0&&(vk==0x2C||vk==0x86||vk==0x87))L("  listener hook vk 0x"+vk.ToString("X")+" msg 0x"+wp.ToString("X"));return CallNextHookEx(IntPtr.Zero,c,wp,lp);};L("hook set "+(SetWindowsHookEx(13,hp,GetModuleHandle(null),0)!=IntPtr.Zero));}
   var tm=new System.Windows.Forms.Timer{Interval=20};bool d=false;tm.Tick+=(s,e)=>{bool n=(GetAsyncKeyState(0x2C)&0x8000)!=0||(GetAsyncKeyState(0x86)&0x8000)!=0;if(n&&!d)L("  listener GetAsyncKeyState sees key");d=n;};tm.Start();
   Application.Run(); return; }
  if(a[0]=="window"){ var f=new Form{Text="win "+IL(),TopMost=true,Width=300,Height=200};f.Shown+=(s,e)=>{f.Activate();SetForegroundWindow(f.Handle);};Application.Run(f);return;}
  // driver
  string me=Process.GetCurrentProcess().MainModule.FileName;
  foreach(string mode in new[]{"nohook","hook"}){ L("=== listener "+mode);
   int lp0=Low(me,"listen \""+log+"\" "+mode);Thread.Sleep(2000);
   foreach(bool high in new[]{false,true}){
    int wp0=high?Process.Start(new ProcessStartInfo(me,"window \""+log+"\""){UseShellExecute=false}).Id:Low(me,"window \""+log+"\"");
    Thread.Sleep(2500);foreach(var q in Process.GetProcesses())if(q.ProcessName.StartsWith("ScreenClipping")||q.ProcessName.StartsWith("SnippingTool")){try{q.Kill();}catch{}}
    Thread.Sleep(500);try{SetForegroundWindow(Process.GetProcessById(wp0).MainWindowHandle);}catch{}Thread.Sleep(500);int fp;GetWindowThreadProcessId(GetForegroundWindow(),out fp);
    L("window token "+ILof(wp0));L("-- "+(high?"ELEVATED":"normal")+" window; in front: "+(fp==wp0)+" ("+Process.GetProcessById(fp).ProcessName+")");
    foreach(byte vk in new byte[]{0x86,0x2C}){L(" send 0x"+vk.ToString("X"));keybd_event(vk,0,0,UIntPtr.Zero);Thread.Sleep(150);keybd_event(vk,0,2,UIntPtr.Zero);Thread.Sleep(900);}
    Process.GetProcessById(wp0).Kill();Thread.Sleep(500);
   }
   Process.GetProcessById(lp0).Kill();Thread.Sleep(300);
  }
 }
 static int Low(string me,string args){IntPtr t,n,sid;OpenProcessToken(GetCurrentProcess(),0xF01FF,out t);DuplicateTokenEx(t,0xF01FF,IntPtr.Zero,2,1,out n);ConvertStringSidToSid("S-1-16-8192",out sid);var m=new TML{Sid=sid,Attr=0x20};
  if(!SetTokenInformation(n,25,ref m,Marshal.SizeOf(typeof(TML))+GetLengthSid(sid)))L("set IL failed "+Marshal.GetLastWin32Error());
  var si=new SI();si.cb=Marshal.SizeOf(typeof(SI));PI pi;if(!CreateProcessAsUser(n,me,"\""+me+"\" "+args,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,null,ref si,out pi))L("CPAU failed "+Marshal.GetLastWin32Error());return pi.pid;}
}
