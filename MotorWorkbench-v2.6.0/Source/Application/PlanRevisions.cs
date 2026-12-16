using System;
using System.Linq;
using System.IO;

namespace MotorWorkbench
{
    // Capture the exact outgoing revision before replacing the legacy-compatible active XML.
    internal static class PlanRevisions
    {
        internal static void Archive(BenchPreset previous)
        {
            using(var db=new BenchDatabase())
                db.Query("INSERT INTO revisions(name,saved,plan) VALUES(?,?,?)",previous.Name,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),JointModuleProfile.Json.Serialize(previous));
        }

        internal static object List()
        {
            if(!File.Exists(BenchDatabase.Location)) return new object[0];
            using(var db=new BenchDatabase())
                return db.Query("SELECT rev,name,saved FROM revisions ORDER BY rev DESC")
                    .Select(r=>new {revision=r[0],name=r[1],saved=r[2]}).ToArray();
        }

        internal static BenchPreset Load(string revision)
        {
            using(var db=new BenchDatabase())
            {
                var row=db.Query("SELECT plan FROM revisions WHERE rev=?",revision).SingleOrDefault();
                if(row==null) throw new ArgumentException("未找到此方案修订。");
                return JointModuleProfile.Json.Deserialize<BenchPreset>(row[0]);
            }
        }
    }
}
