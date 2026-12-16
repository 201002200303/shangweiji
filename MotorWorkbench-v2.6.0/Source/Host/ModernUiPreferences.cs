using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MotorWorkbench
{
    internal static class ModernUiPreferences
    {
        static readonly object gate = new object();
        static readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };

        static string FilePath(string file)
        {
            string directory = Environment.GetEnvironmentVariable("MWB_TEST_PREFS") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MotorWorkbench");
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, file);
        }

        public static object Read(string file="ui-prefs.json")
        {
            lock (gate)
            {
                try
                {
                    string path = FilePath(file);
                    if (File.Exists(path)) return json.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                return new Dictionary<string, object>();
            }
        }

        public static void Write(Dictionary<string, object> prefs,string file="ui-prefs.json")
        {
            lock (gate)
            {
                string path=FilePath(file);
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    File.WriteAllText(temp,json.Serialize(prefs),Encoding.UTF8);
                    if(File.Exists(path)) File.Replace(temp,path,null);
                    else File.Move(temp,path);
                }
                finally { if(File.Exists(temp)) File.Delete(temp); }
            }
        }
    }
}
