using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MotorWorkbench
{
    // Single-user Windows store. All user text is bound with SQLITE_TRANSIENT, never parsed as SQL.
    internal sealed class BenchDatabase : IDisposable
    {
        const string Library="winsqlite3.dll";
        const CallingConvention C=CallingConvention.Cdecl;
        [DllImport(Library,CallingConvention=C,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int sqlite3_open16(string path,out IntPtr db);
        [DllImport(Library,CallingConvention=C)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Library,CallingConvention=C)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
        [DllImport(Library,CallingConvention=C)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(Library,CallingConvention=C,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int bytes,out IntPtr stmt,IntPtr tail);
        [DllImport(Library,CallingConvention=C,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int sqlite3_bind_text16(IntPtr stmt,int index,string value,int length,IntPtr destructor);
        [DllImport(Library,CallingConvention=C)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Library,CallingConvention=C)] static extern int sqlite3_column_count(IntPtr stmt);
        [DllImport(Library,CallingConvention=C)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int column);
        [DllImport(Library,CallingConvention=C)] static extern int sqlite3_finalize(IntPtr stmt);

        IntPtr db;
        internal static string Location { get { return Path.Combine(JointModuleProfile.Root,"workbench.sqlite3"); } }
        internal BenchDatabase()
        {
            Directory.CreateDirectory(JointModuleProfile.Root);
            try
            {
                Check(sqlite3_open16(Location,out db));
                Check(sqlite3_busy_timeout(db,3000));
                int version=int.Parse(Query("PRAGMA user_version")[0][0]);
                if (version>1) throw new InvalidDataException("产品与标定库版本较新，原库已保留。");
                if (version==0) Transaction(delegate {
                    Query("CREATE TABLE IF NOT EXISTS products(id TEXT PRIMARY KEY COLLATE NOCASE, spec TEXT NOT NULL)");
                    Query("CREATE TABLE IF NOT EXISTS measurements(id TEXT PRIMARY KEY, evidence TEXT NOT NULL)");
                    Query("CREATE TABLE IF NOT EXISTS revisions(rev INTEGER PRIMARY KEY, name TEXT NOT NULL, saved TEXT NOT NULL, plan TEXT NOT NULL)");
                    Query("PRAGMA user_version=1");
                });
            }
            catch { Dispose(); throw; }
        }
        void Check(int rc)
        {
            if (rc!=0) throw new IOException("本机数据库 · "+(db==IntPtr.Zero?rc.ToString():Marshal.PtrToStringUni(sqlite3_errmsg16(db))));
        }
        internal void Transaction(Action action)
        {
            Query("BEGIN IMMEDIATE");
            try { action(); Query("COMMIT"); }
            catch { Query("ROLLBACK"); throw; }
        }
        internal List<string[]> Query(string sql,params string[] args)
        {
            IntPtr statement;
            Check(sqlite3_prepare16_v2(db,sql,-1,out statement,IntPtr.Zero));
            try
            {
                for(int i=0;i<args.Length;++i)
                    Check(sqlite3_bind_text16(statement,i+1,args[i],checked(args[i].Length*2),new IntPtr(-1)));
                var rows=new List<string[]>();
                int rc;
                while((rc=sqlite3_step(statement))==100)
                {
                    var row=new string[sqlite3_column_count(statement)];
                    for(int i=0;i<row.Length;i++) row[i]=Marshal.PtrToStringUni(sqlite3_column_text16(statement,i));
                    rows.Add(row);
                }
                if (rc!=101) Check(rc);
                return rows;
            }
            finally { sqlite3_finalize(statement); }
        }
        public void Dispose()
        {
            if (db!=IntPtr.Zero) { sqlite3_close(db); db=IntPtr.Zero; }
        }
    }
}
