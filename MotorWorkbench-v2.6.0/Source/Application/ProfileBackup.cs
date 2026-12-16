using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace MotorWorkbench
{
    // Retain the original XML/JSON independently of .bak and of the SQLite history.
    internal static class ProfileBackup
    {
        internal static string Snapshot { get { return Path.Combine(JointModuleProfile.Root,"Rollback","before-v2.7.0"); } }
        internal static void Capture()
        {
            string root=JointModuleProfile.Root;
            if(Directory.Exists(Snapshot)) return;
            Directory.CreateDirectory(root);
            string pending=Snapshot+"-"+Guid.NewGuid().ToString("N")+".pending";
            var names=new List<string>{"bench_presets.xml","bench_context.json","ui-prefs.json",
                Path.Combine("Profiles","joint-modules.json")};
            names.AddRange(Directory.GetFiles(root,"bench-*.json").Select(file=>Path.GetFileName(file)));
            var lines=new List<string>();
            Directory.CreateDirectory(pending);
            using (var sha=SHA256.Create())
                foreach(string name in names)
                {
                    string src=Path.Combine(root,name);
                    if(!File.Exists(src)) continue;
                    string dst=Path.Combine(pending,name);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(src,dst);
                    using(var f=File.OpenRead(dst))
                        lines.Add(BitConverter.ToString(sha.ComputeHash(f)).Replace("-","")+"  "+name);
                }
            File.WriteAllLines(Path.Combine(pending,"SHA256SUMS.txt"),lines);
            Directory.Move(pending,Snapshot);
        }
    }
}
