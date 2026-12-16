using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    internal static class CodexClient
    {
        const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
        const string Missing = "未检测到可用的 Codex。请在这台电脑上安装或更新官方 Codex 并登录，再点「重新检测」。";
        const string Login = "请先在这台电脑的 Codex 中登录 ChatGPT，再点「重新检测」。不会复制其他电脑的登录。";
        const string LoginFailed = "无法完成 Codex 登录检查。请在本机打开 Codex 完成登录后重试。";
        const string Failed = "Codex 没有完成整理。请检查网络、登录状态及可用额度，或改用本地规则。";
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static readonly ConcurrentDictionary<Task,byte> running=new ConcurrentDictionary<Task,byte>();

        // Give a cancelled process time to exit and remove its working directory
        // when the user quits the tray application in the middle of a request.
        internal static async Task FinishAsync()
        {
            var pending=running.Keys.ToArray();
            if(pending.Length>0)await Task.WhenAny(Task.WhenAll(pending),Task.Delay(2500)).ConfigureAwait(false);
        }

        // Verify the signature before running a standalone CLI discovered on
        // PATH. Never resolve via the working directory, .cmd files or a shell.
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct FileInfoW {
            public uint size;
            [MarshalAs(UnmanagedType.LPWStr)] public string path;
            public IntPtr handle,knownSubject;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Trust {
            public uint size;
            public IntPtr policy,client;
            public uint ui,revocation,choice;
            public IntPtr file;
            public uint action;
            public IntPtr state,context;
            public uint flags,uiContext;
            public IntPtr signature;
        }
        [DllImport("wintrust.dll",ExactSpelling=true)]
        static extern int WinVerifyTrust(IntPtr hwnd,ref Guid policy,ref Trust data);
        static bool Signed(string path)
        {
            if(!File.Exists(path))return false;
            try {
                using(var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(path))) {
                    string name=cert.GetNameInfo(X509NameType.SimpleName,false);
                    if(!String.Equals(name,"OpenAI OpCo, LLC",StringComparison.OrdinalIgnoreCase)
                        && !String.Equals(name,"OpenAI, L.L.C.",StringComparison.OrdinalIgnoreCase))return false;
                }
                var info=new FileInfoW{size=(uint)Marshal.SizeOf(typeof(FileInfoW)),path=path};
                var ptr=Marshal.AllocHGlobal((int)info.size);
                try {
                    Marshal.StructureToPtr(info,ptr,false);
                    var policy=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                    var data=new Trust{size=(uint)Marshal.SizeOf(typeof(Trust)),ui=2,choice=1,file=ptr,flags=0x1000};
                    return WinVerifyTrust(new IntPtr(-1),ref policy,ref data)==0;
                } finally {Marshal.DestroyStructure(ptr,typeof(FileInfoW));Marshal.FreeHGlobal(ptr);}
            } catch {return false;}
        }
        // The npm launchers are scripts. Probe only the official package's
        // native payload, including hoisted, nested and older vendor layouts.
        static IEnumerable<string> NativeCandidates(string dir)
        {
            yield return Path.Combine(dir,"codex.exe");
            string modules=string.Equals(Path.GetFileName(dir),".bin",StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(dir) : Path.Combine(dir,"node_modules");
            string scope=Path.Combine(modules,"@openai");
            if(!Directory.Exists(scope))yield break;
            var arch=Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432")
                ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            bool arm=string.Equals(arch,"ARM64",StringComparison.OrdinalIgnoreCase);
            string platform=arm?"codex-win32-arm64":"codex-win32-x64";
            string triple=arm?"aarch64-pc-windows-msvc":"x86_64-pc-windows-msvc";
            string cli=Path.Combine(scope,"codex");
            foreach(var package in new[]{ Path.Combine(cli,"node_modules","@openai",platform),
                Path.Combine(scope,platform), cli }) {
                var vendor=Path.Combine(package,"vendor",triple);
                yield return Path.Combine(vendor,"bin","codex.exe");
                yield return Path.Combine(vendor,"codex","codex.exe");
            }
        }

        internal static string Locate()
        {
            return Locate(CancellationToken.None);
        }

        static string Locate(CancellationToken token)
        {
            try {
                var packages=new Windows.Management.Deployment.PackageManager().FindPackagesForUser("",Family);
                foreach(var package in packages) {
                    try {
                        if(package.IsDevelopmentMode || !string.Equals(package.Id.FamilyName,Family,StringComparison.OrdinalIgnoreCase))
                            continue;
                        var path=Path.Combine(package.InstalledLocation.Path,"app","resources","codex.exe");
                        if(!File.Exists(path))continue;
                        if(package.SignatureKind==Windows.ApplicationModel.PackageSignatureKind.Store || Signed(path))return path;
                    } catch { /* A package may be mid-update. */ }
                }
            } catch { /* unpackaged Windows CLI below */ }
            string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var folders=new[]{Path.Combine(home,".codex","bin"),Path.Combine(home,".local","bin"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"npm")}
                .Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(';'))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach(var folder in folders) {
                token.ThrowIfCancellationRequested();
                try {
                    var dir=folder.Trim().Trim('"');
                    if(dir.Length<3 || dir[1]!=':' || dir[2]!='\\' || !Char.IsLetter(dir[0]))continue;
                    foreach(var exe in NativeCandidates(Path.GetFullPath(dir))) {
                        token.ThrowIfCancellationRequested();
                        if(Signed(exe))return exe;
                    }
                } catch(OperationCanceledException) { throw; }
                  catch { }
            }
            return null;
        }

        // No conversation in argv, session files, or the schema. Use a fresh
        // working directory and no user-defined MCP servers, plugins or hooks.
        internal const string Arguments =
            "--no-daemon -a never exec --ephemeral --ignore-user-config --skip-git-repo-check --sandbox read-only --color never " +
            "-c features.shell_tool=false -c features.unified_exec=false -c features.apps=false -c features.plugins=false " +
            "-c features.hooks=false -c features.multi_agent=false -c features.memories=false -c features.shell_snapshot=false " +
            "-c web_search=disabled -c project_doc_max_bytes=0 -c model_reasoning_effort=low " +
            "-c history.persistence=none -c analytics.enabled=false -c feedback.enabled=false --output-schema schema.json -";

        internal enum State { Missing, SignedOut, Ready, Other }
        enum Command { Status, Login, Extract }

        internal static async Task<State> StatusAsync(bool login,CancellationToken token)
        {
            string exe=await LocateAsync(token).ConfigureAwait(false);
            if(exe==null)return State.Missing;
            // The account may have changed after the previous status display.
            // Never replace a different authentication method via this button.
            var status=await CheckAsync(exe,token).ConfigureAwait(false);
            if(login && status==State.SignedOut) {
                await Invoke(exe,Command.Login,null,token).ConfigureAwait(false);
                status=await CheckAsync(exe,token).ConfigureAwait(false);
            }
            return status;
        }

        internal static async Task<string> RunAsync(string prompt,CancellationToken token)
        {
            if(string.IsNullOrWhiteSpace(prompt))throw new InvalidOperationException(Failed);
            string exe=await LocateAsync(token).ConfigureAwait(false);
            if(exe==null)throw new InvalidOperationException(Missing);
            if(await CheckAsync(exe,token).ConfigureAwait(false)!=State.Ready)throw new InvalidOperationException(Login);
            return (await Invoke(exe,Command.Extract,prompt,token).ConfigureAwait(false)).Output;
        }

        sealed class Result
        {
            internal int ExitCode;
            internal string Output,Error;
        }

        static async Task<State> CheckAsync(string exe,CancellationToken token)
        {
            var result=await Invoke(exe,Command.Status,null,token).ConfigureAwait(false);
            return ParseStatus(result.ExitCode,result.Output,result.Error);
        }

        // The CLI reports both "Not logged in" and configuration failures with
        // exit code 1. Only the exact signed-out response should offer login.
        internal static State ParseStatus(int code,string output,string error)
        {
            bool ready=false, signedOut=false, other=false;
            foreach(var line in ((output??"")+"\n"+(error??"")).Split('\r','\n')) {
                string text=line.Trim();
                if(text.Equals("Logged in using ChatGPT",StringComparison.OrdinalIgnoreCase))ready=true;
                else if(text.Equals("Not logged in",StringComparison.OrdinalIgnoreCase))signedOut=true;
                else if(text.StartsWith("Logged in using ",StringComparison.OrdinalIgnoreCase) ||
                        text.StartsWith("API key configured",StringComparison.OrdinalIgnoreCase))other=true;
            }
            if(code==0 && ready && !other && !signedOut)return State.Ready;
            if(code==0 && other && !ready && !signedOut)return State.Other;
            if(code==1 && signedOut && !ready && !other)return State.SignedOut;
            throw new InvalidOperationException(LoginFailed);
        }

        // On .NET Framework a pending pipe read need not observe cancellation.
        // Race the operation against a signal. A late fault is observed without
        // ever showing CLI output, credentials or provider diagnostics.
        static async Task<T> Bounded<T>(Task<T> work,CancellationToken token)
        {
            var stop=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(token.Register(()=>stop.TrySetResult(true))) {
                if(await Task.WhenAny(work,stop.Task).ConfigureAwait(false)!=work) {
                    _=work.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
                    token.ThrowIfCancellationRequested();
                }
                var result=await work.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return result;
            }
        }

        static async Task<string> LocateAsync(CancellationToken cancel)
        {
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                timeout.CancelAfter(12000);
                var token=timeout.Token;
                try {
                    return await Bounded(Task.Run(()=>Locate(token),token),token).ConfigureAwait(false);
                } catch {
                    cancel.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("未能完成本机 Codex 检测，请稍后重新检测。");
                }
            }
        }

        static async Task<string> Drain(StreamReader reader,int limit,CancellationToken token)
        {
            using(reader) {
                var chars=new char[4096];
                var collected=new StringBuilder();
                bool overflow=false;
                try {
                    int n;
                    while((n=await reader.ReadAsync(chars,0,chars.Length).ConfigureAwait(false))!=0) {
                        token.ThrowIfCancellationRequested();
                        if(limit==0)continue; // Discard browser login URLs and codes.
                        if(n>limit-collected.Length)overflow=true;
                        if(!overflow)collected.Append(chars,0,n);
                    }
                    return overflow?null:collected.ToString().Trim();
                } finally {Array.Clear(chars,0,chars.Length);}
            }
        }

        static async Task WriteInput(Stream input,string prompt,CancellationToken token)
        {
            using(input) {
                if(prompt==null)return;
                var bytes=Utf8.GetBytes(prompt);
                try {
                    token.ThrowIfCancellationRequested();
                    await input.WriteAsync(bytes,0,bytes.Length,token).ConfigureAwait(false);
                } finally {Array.Clear(bytes,0,bytes.Length);}
            }
        }

        static async Task<Result> Exchange(Process process,Task exited,Command command,string prompt,CancellationToken token)
        {
            var stdout=Drain(process.StandardOutput,command==Command.Login?0:65540,token);
            var stderr=Drain(process.StandardError,command==Command.Login?0:65536,token);
            var stdin=WriteInput(process.StandardInput.BaseStream,command==Command.Extract?prompt:null,token);
            await Task.WhenAll(stdout,stderr,stdin,exited).ConfigureAwait(false);
            return new Result{ExitCode=process.ExitCode,Output=stdout.Result,Error=stderr.Result};
        }

        static async Task<Result> RunProcess(string exe,Command command,string prompt,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string folder=Path.Combine(Path.GetTempPath(),"Wxta-Codex-"+Guid.NewGuid().ToString("N"));
            string schema=Path.Combine(folder,"schema.json");
            try {
                Directory.CreateDirectory(folder);
                if(command==Command.Extract)File.WriteAllText(schema,AiTasks.Schema,Utf8);
                var start=new ProcessStartInfo {
                    FileName=exe,Arguments=command==Command.Status?"login status":command==Command.Login?"login":Arguments,
                    WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    StandardOutputEncoding=Utf8,StandardErrorEncoding=Utf8
                };
                foreach(string key in start.EnvironmentVariables.Keys.Cast<string>().ToArray())
                    if((key.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase) &&
                            !key.Equals("CODEX_HOME",StringComparison.OrdinalIgnoreCase)) ||
                        key.StartsWith("OPENAI_",StringComparison.OrdinalIgnoreCase))
                        start.EnvironmentVariables.Remove(key);

                var exited=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using(var process=new Process{StartInfo=start,EnableRaisingEvents=true}) {
                    process.Exited+=(s,e)=>exited.TrySetResult(true);
                    token.ThrowIfCancellationRequested();
                    if(!process.Start())throw new InvalidOperationException();
                    try {
                        // Keep both the pipe operations and cleanup off the UI
                        // thread. A child may keep a redirected handle open.
                        var io=Task.Run(()=>Exchange(process,exited.Task,command,prompt,token),token);
                        return await Bounded(io,token).ConfigureAwait(false);
                    } finally {
                        try{if(!process.HasExited){process.Kill();process.WaitForExit(800);}}catch{}
                        exited.TrySetResult(true);
                    }
                }
            } finally {
                try{File.Delete(schema);}catch{}
                try{Directory.Delete(folder,false);}catch{}
            }
        }

        static async Task<Result> Invoke(string exe,Command command,string prompt,CancellationToken cancel)
        {
            Result result;
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                timeout.CancelAfter(command==Command.Status?12000:command==Command.Login?180000:90000);
                var token=timeout.Token;
                try {
                    // Process startup and shutdown can themselves block. The
                    // worker owns the process and its cleanup even on timeout.
                    var run=Task.Run(()=>RunProcess(exe,command,prompt,token),token);
                    running.TryAdd(run,0);
                    _=run.ContinueWith(t=>running.TryRemove(t,out _),CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                    result=await Bounded(run,token).ConfigureAwait(false);
                } catch {
                    cancel.ThrowIfCancellationRequested();
                    if(timeout.IsCancellationRequested)throw new InvalidOperationException("等待 Codex 超时，请检查网络后重试。");
                    throw new InvalidOperationException(command==Command.Extract?Failed:LoginFailed);
                }
            }
            if(command==Command.Status) {
                if(result.Output==null || result.Error==null)throw new InvalidOperationException(LoginFailed);
            } else if(command==Command.Login) {
                if(result.ExitCode!=0)throw new InvalidOperationException(LoginFailed);
            } else if(result.ExitCode!=0 || string.IsNullOrWhiteSpace(result.Output)) {
                var err=result.Error??"";
                if(err.Contains("unexpected argument") || err.Contains("unrecognized option"))
                    throw new InvalidOperationException("本机 Codex 版本不支持所需参数。请更新 Codex 后重试。");
                if(err.Contains("429") || err.Contains("usage limit"))
                    throw new InvalidOperationException("Codex 暂时达到使用限制，请稍后重试或改用本地规则。");
                throw new InvalidOperationException(Failed);
            }
            return result;
        }
    }
}
