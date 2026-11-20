using System;
using System.IO;
using System.Xml.Linq;

namespace MotorWorkbench
{
    internal sealed class TrialWorkspace
    {
        public TrialDocument Document;
        public string RecipePath, LogPath;
        public bool Running;
        public int Row;

        public static string PathForApp { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"last-trial.xml"); } }

        public void Save(string path)
        {
            TrialDocument.Write(path,new XElement("MotorWorkbenchWorkspace",new XAttribute("version",1),
                new XAttribute("recipe",RecipePath??""),new XAttribute("log",LogPath??""),
                new XAttribute("running",Running),new XAttribute("row",Row),Document.ToXml()));
        }

        public static TrialWorkspace Load(string path)
        {
            var xml=TrialDocument.ReadXml(path);
            if(xml.Name!="MotorWorkbenchWorkspace"||(int?)xml.Attribute("version")!=1||xml.Element("MotorWorkbenchTrial")==null)
                throw new FormatException("无法读取上次试验的自动保存文件。");
            return new TrialWorkspace {Document=TrialDocument.FromXml(xml.Element("MotorWorkbenchTrial"),path,false),
                RecipePath=(string)xml.Attribute("recipe"),LogPath=(string)xml.Attribute("log"),
                Running=(bool?)xml.Attribute("running")??false,Row=(int?)xml.Attribute("row")??0};
        }
    }
}
