using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MeroTools.ProjectManager
{
    internal sealed class ConsoleErrorItem
    {
        internal string firstLine;
        internal string fullMessage;
        internal string file;
        internal int line;
    }

    /// <summary>
    /// Reads Unity Console errors (compile errors & runtime errors) via LogEntries reflection,
    /// formats them for clipboard copy or saves them to the dedicated MeroToolsPMData/ErrorLogs folder.
    /// </summary>
    internal static class ConsoleErrorExporter
    {
        // Unity LogEntry mode error flags (Error | Assert | Log(none) | Fatal | AssetImportError | ScriptingError | ScriptCompileError | ScriptingAssertion | ScriptingException)
        const int ErrorModeMask=(1<<0)|(1<<1)|(1<<4)|(1<<6)|(1<<8)|(1<<11)|(1<<16)|(1<<17);

        internal static string LogDirectory
        {
            get
            {
                string root=Path.GetDirectoryName(Application.dataPath) ?? ".";
                return Path.Combine(root,Store.Folder,"ErrorLogs");
            }
        }

        internal static void GetCounts(out int errors,out int warnings,out int logs)
        {
            errors=0;warnings=0;logs=0;
            try
            {
                var leType=typeof(EditorWindow).Assembly.GetType("UnityEditor.LogEntries");
                if(leType==null)return;
                var m=leType.GetMethod("GetCountsByType",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static);
                if(m==null)return;
                var args=new object[]{0,0,0};
                m.Invoke(null,args);
                errors=(int)args[0];
                warnings=(int)args[1];
                logs=(int)args[2];
            }
            catch { }
        }

        internal static List<ConsoleErrorItem> CollectErrors(int maxItems=200)
        {
            var result=new List<ConsoleErrorItem>();
            try
            {
                var asm=typeof(EditorWindow).Assembly;
                var leType=asm.GetType("UnityEditor.LogEntries");
                var entryType=asm.GetType("UnityEditor.LogEntry");
                if(leType==null || entryType==null)return result;

                var startM=leType.GetMethod("StartGettingEntries",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static);
                var endM=leType.GetMethod("EndGettingEntries",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static);
                var getM=leType.GetMethod("GetEntryInternal",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static);
                if(startM==null || endM==null || getM==null)return result;

                var msgF=entryType.GetField("message",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
                var fileF=entryType.GetField("file",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
                var lineF=entryType.GetField("line",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
                var modeF=entryType.GetField("mode",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
                if(msgF==null || modeF==null)return result;

                int total=(int)startM.Invoke(null,null);
                try
                {
                    var entry=Activator.CreateInstance(entryType);
                    for(int i=0;i<total && result.Count<maxItems;i++)
                    {
                        getM.Invoke(null,new[]{i,entry});
                        int mode=(int)modeF.GetValue(entry);
                        if((mode & ErrorModeMask)==0)continue;
                        string full=msgF.GetValue(entry) as string ?? "";
                        string first=full;
                        int nl=full.IndexOf('\n');
                        if(nl>=0)first=full.Substring(0,nl).Trim();
                        string file=fileF?.GetValue(entry) as string ?? "";
                        int line=lineF!=null?(int)lineF.GetValue(entry):0;
                        result.Add(new ConsoleErrorItem{firstLine=first,fullMessage=full.Trim(),file=file,line=line});
                    }
                }
                finally { endM.Invoke(null,null); }
            }
            catch { }
            return result;
        }

        internal static string BuildReportText(List<ConsoleErrorItem> items)
        {
            var sb=new StringBuilder();
            sb.AppendLine("=== MeroTools Project Manager / Console エラーレポート ===");
            sb.AppendLine($"出力日時: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Unity: {Application.unityVersion} ({EditorUserBuildSettings.activeBuildTarget})");
            var scene=SceneManager.GetActiveScene();
            sb.AppendLine($"現在のシーン: {(string.IsNullOrEmpty(scene.path)?scene.name:scene.path)}");
            sb.AppendLine($"エラー件数: {items.Count} 件");
            sb.AppendLine();
            for(int i=0;i<items.Count;i++)
            {
                var it=items[i];
                sb.AppendLine($"--- [{i+1}/{items.Count}] ---");
                if(!string.IsNullOrEmpty(it.file))
                    sb.AppendLine($"場所: {it.file}{(it.line>0?":"+it.line:"")}");
                sb.AppendLine(it.fullMessage);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        internal static string CopyErrorsToClipboard()
        {
            var items=CollectErrors();
            if(items.Count==0)return "現在 Console にエラーはありません。";
            EditorGUIUtility.systemCopyBuffer=BuildReportText(items);
            return $"エラー {items.Count} 件をクリップボードへコピーしました。";
        }

        internal static string SaveErrorsToFile(out string savedPath)
        {
            savedPath="";
            var items=CollectErrors();
            if(items.Count==0)return "現在 Console にエラーはありません。";
            string dir=LogDirectory;
            Directory.CreateDirectory(dir);
            string fileName=$"ErrorLog_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
            savedPath=Path.Combine(dir,fileName);
            File.WriteAllText(savedPath,BuildReportText(items),new UTF8Encoding(true));
            return $"エラー {items.Count} 件を保存しました：{Store.Folder}/ErrorLogs/{fileName}";
        }

        internal static void OpenLogFolder()
        {
            string dir=LogDirectory;
            Directory.CreateDirectory(dir);
            EditorUtility.RevealInFinder(dir);
        }
    }
}
