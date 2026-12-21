param([ValidateSet('Check','Enum','Validate','Clock','Replay','Surface','WSI','Firmware','Guest')][string]$Mode='Check',[switch]$Verify,[switch]$Quiet)
$ErrorActionPreference='Stop'
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$log = Join-Path $PSScriptRoot "permission-$Mode.log"
try {
 $currentId = [Security.Principal.WindowsIdentity]::GetCurrent()
 if([Security.Principal.WindowsPrincipal]::new($currentId).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator privileges still enabled. Stopped.'}
 $expectedSid = $currentId.User.Value
 if(-not ('Token073' -as [type])){
 Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Token073 {
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool GetTokenInformation(IntPtr token,int cls,IntPtr data,int size,out int used);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr p,int access,out IntPtr token);
 [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool SetTokenInformation(IntPtr token,int cls,IntPtr data,int size);
 [StructLayout(LayoutKind.Sequential)] struct Label {public IntPtr Sid;public uint Attributes;}
 public static void Lower(){
  if(new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))throw new Exception("admin still enabled");
  IntPtr t;
  if(!OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle,0x88,out t))throw new System.ComponentModel.Win32Exception();
  var sid=new System.Security.Principal.SecurityIdentifier("S-1-16-8192");
  int n=Marshal.SizeOf(typeof(Label));
  IntPtr buf=Marshal.AllocHGlobal(n+sid.BinaryLength);
  try {
   byte[] b=new byte[sid.BinaryLength];sid.GetBinaryForm(b,0);
   IntPtr loc=IntPtr.Add(buf,n);Marshal.Copy(b,0,loc,b.Length);
   Marshal.StructureToPtr(new Label{Sid=loc,Attributes=32},buf,false);
   if(!SetTokenInformation(t,25,buf,n+b.Length))throw new System.ComponentModel.Win32Exception();
  }finally{Marshal.FreeHGlobal(buf);CloseHandle(t);}
 }
 public static int Shell(){int id;GetWindowThreadProcessId(GetShellWindow(),out id);return id;}
 public static string Info(int pid){
  IntPtr token; int used;
  using(var p=System.Diagnostics.Process.GetProcessById(pid)){
   if(!OpenProcessToken(p.Handle,10,out token))throw new System.ComponentModel.Win32Exception();
   var b=Marshal.AllocHGlobal(1024);
   try {
    var id=new System.Security.Principal.WindowsIdentity(token);
    string s=p.ProcessName+" "+pid+" "+id.User.Value+" admin="+new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    foreach(int k in new int[]{18,20,25}){
     if(!GetTokenInformation(token,k,b,k==25?1024:4,out used))throw new System.ComponentModel.Win32Exception();
     s+=" "+k+"="+(k==25?new System.Security.Principal.SecurityIdentifier(Marshal.ReadIntPtr(b)).Value:Marshal.ReadInt32(b).ToString());
    }
    return s;
   }finally{Marshal.FreeHGlobal(b);CloseHandle(token);}
  }
 }
}
'@
 }

 if(!$Verify){
  [Token073]::Lower()
  $opts=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-Mode',$Mode,'-Verify')
  if($Quiet){$opts+='-Quiet'}
  & $ps @opts
  exit $LASTEXITCODE
 }
 $env:PSModulePath="$PSHOME\Modules"
 Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1" -Force
 $identity=[Token073]::Info($PID)
 "$(Get-Date -Format o) $identity"|Tee-Object -FilePath $log -Append
 # Dynamically verify current Windows account SID (works for any RID, Microsoft Account S-1-12-1-*, or Domain SID),
 # non-admin token (admin=False), never TokenElevationTypeFull (18=(1|3)), and Medium Mandatory Integrity Level (25=S-1-16-8192).
 $escapedSid = [regex]::Escape($expectedSid)
 if($identity -notmatch " $escapedSid admin=False 18=(1|3) 20=(0|1) 25=S-1-16-8192$"){
  throw "Unexpected identity or integrity ($identity). Expected SID=$expectedSid, admin=False, 18=(1|3), 25=S-1-16-8192. Stopped."
 }
 & (Join-Path $PSScriptRoot 'Start-NVIDIA.ps1') -Mode $Mode |Tee-Object -FilePath $log -Append
 "DONE $Mode $(Get-Date -Format o)"|Tee-Object -FilePath $log -Append
 if(!$Quiet){Read-Host 'Press Enter to close'}
 exit 0
}catch{
 "FAILED $(Get-Date -Format o) $_"|Tee-Object -FilePath $log -Append
 if(!$Quiet){Read-Host 'Press Enter to close'}
 exit 1
}
