using System;
using System.IO;
using System.Text;

namespace WindowShelf
{
    // Never include window captions, paths, command lines or exception messages.
    internal static class Diagnostics
    {
        internal static void Write(string action,Exception error=null)
        {
            try
            {
                string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowShelf");
                Directory.CreateDirectory(dir);
                var path=Path.Combine(dir,typeof(Program).Assembly==System.Reflection.Assembly.GetEntryAssembly()
                    ? "runtime.log" : "tests.log");
                var info=new FileInfo(path);
                if(info.Exists && info.Length>=256*1024)
                {
                    File.Copy(path,path+".1",true);
                    File.Delete(path);
                }
                if(error!=null)
                {
                    var fault=error.GetBaseException();
                    action+=" "+fault.GetType().Name+" "+fault.TargetSite?.DeclaringType?.FullName+"."+fault.TargetSite?.Name;
                }
                File.AppendAllText(path,$"{DateTimeOffset.Now:O} [{Native.Pid}] {action}"+Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch(Exception) { } // Logging must never interrupt recovery.
        }
    }
}
