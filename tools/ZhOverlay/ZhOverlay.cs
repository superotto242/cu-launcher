using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CulZhOverlay
{
    /// <summary>
    /// 通用「界面文字替换」插件：
    /// 每 0.5 秒扫一遍场景里所有 TMP / UGUI 文本，命中词表就换成中文。
    /// 词表：BepInEx\config\cul-zh.tsv（每行 英文<TAB>中文，# 开头为注释）
    /// 未收录的英文会累计写到 BepInEx\config\cul-zh-unknown.txt，方便事后补词表。
    /// </summary>
    [BepInPlugin("cul.zh.overlay", "CUL 界面中文", "1.0.0")]
    public class ZhOverlay : BaseUnityPlugin
    {
        private readonly Dictionary<string, string> _dict = new Dictionary<string, string>();
        private readonly HashSet<string> _unknown = new HashSet<string>();
        private readonly HashSet<string> _assets = new HashSet<string>();
        private string _dictPath;
        private string _unknownPath;
        private string _assetsPath;
        private DateTime _dictStamp;
        private DateTime _lastFlush = DateTime.MinValue;

        private void Awake()
        {
            _dictPath = Path.Combine(Paths.ConfigPath, "cul-zh.tsv");
            _unknownPath = Path.Combine(Paths.ConfigPath, "cul-zh-unknown.txt");
            _assetsPath = Path.Combine(Paths.ConfigPath, "cul-zh-assets.txt");
            ReloadDictionary();
            Logger.LogInfo("[CUL-zh] 词表 " + _dict.Count + " 条：" + _dictPath);
        }

        private void Start()
        {
            StartCoroutine(Loop());
        }

        private IEnumerator Loop()
        {
            var wait = new WaitForSeconds(0.5f);
            while (true)
            {
                try
                {
                    // 词表被外部改动后自动热重载
                    if (File.Exists(_dictPath))
                    {
                        var stamp = File.GetLastWriteTime(_dictPath);
                        if (stamp != _dictStamp) ReloadDictionary();
                    }
                    ScanTexts();
                    FlushUnknown();
                }
                catch (Exception e)
                {
                    Logger.LogWarning("[CUL-zh] 扫描出错：" + e.Message);
                }
                yield return wait;
            }
        }

        private void ReloadDictionary()
        {
            _dict.Clear();
            if (!File.Exists(_dictPath)) return;
            _dictStamp = File.GetLastWriteTime(_dictPath);
            foreach (var raw in File.ReadAllLines(_dictPath, Encoding.UTF8))
            {
                var line = raw.TrimEnd();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var idx = line.IndexOf('\t');
                if (idx <= 0) continue;
                var en = line.Substring(0, idx);
                var zh = line.Substring(idx + 1);
                if (en.Length == 0) continue;
                _dict[en] = zh;
            }
        }

        private void ScanTexts()
        {
            var tmp = Resources.FindObjectsOfTypeAll<TMP_Text>();
            for (int i = 0; i < tmp.Length; i++)
            {
                var t = tmp[i];
                if (t == null) continue;
                bool visible = t.isActiveAndEnabled && t.gameObject != null && t.gameObject.activeInHierarchy;
                Apply(t, t.text, v => t.text = v, visible);
            }

            var ugui = Resources.FindObjectsOfTypeAll<Text>();
            for (int i = 0; i < ugui.Length; i++)
            {
                var t = ugui[i];
                if (t == null) continue;
                bool visible = t.isActiveAndEnabled && t.gameObject != null && t.gameObject.activeInHierarchy;
                Apply(t, t.text, v => t.text = v, visible);
            }
        }

        private void Apply(Component owner, string current, Action<string> setter, bool visible)
        {
            if (string.IsNullOrEmpty(current)) return;

            string zh;
            if (_dict.TryGetValue(current, out zh))
            {
                if (zh != current) setter(zh);
                return;
            }

            // 带数字/换行的动态文本：拿首行再试一次（比如 "Hardness 42"）
            var firstLine = current.Split('\n')[0].Trim();
            if (firstLine.Length > 0 && firstLine != current && _dict.TryGetValue(firstLine, out zh))
            {
                if (current != zh) setter(current.Replace(firstLine, zh));
                return;
            }

            if (!LooksEnglish(current)) return;

            // 可见的进 unknown（我按这个补词表）；不可见的进 assets（多半是预制体默认值，供参考）
            if (visible) _unknown.Add(current);
            else _assets.Add(current);
        }

        private static bool LooksEnglish(string s)
        {
            int letters = 0, cjk = 0;
            for (int i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (c >= 'A' && c <= 'Z') letters++;
                else if (c >= 'a' && c <= 'z') letters++;
                else if (c >= 0x4e00 && c <= 0x9fff) cjk++;
            }
            if (cjk > 0) return false;              // 已有中文就不管
            if (letters < 4) return false;          // 纯数字/符号跳过
            return true;
        }

        private void FlushUnknown()
        {
            if (_unknown.Count == 0 && _assets.Count == 0) return;
            if ((DateTime.UtcNow - _lastFlush).TotalSeconds < 5) return;
            _lastFlush = DateTime.UtcNow;

            try
            {
                if (_unknown.Count > 0)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("# 屏幕上出现过的英文（自动收集，可在 cul-zh.tsv 里补）");
                    foreach (var s in _unknown) sb.AppendLine(s.Replace("\r", " ").Replace("\n", " "));
                    File.WriteAllText(_unknownPath, sb.ToString(), Encoding.UTF8);
                }
                if (_assets.Count > 0)
                {
                    var sb2 = new StringBuilder();
                    sb2.AppendLine("# 已加载但当前不可见的英文（预制体/资源默认值，多半是 bundle 里的文本）");
                    foreach (var s in _assets) sb2.AppendLine(s.Replace("\r", " ").Replace("\n", " "));
                    File.WriteAllText(_assetsPath, sb2.ToString(), Encoding.UTF8);
                }
            }
            catch { /* 忽略写入失败 */ }
        }
    }
}
