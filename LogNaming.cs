using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace SerialScope
{
    // Use literal file name text and a small, explicit list of time/port tokens.
    internal static class LogNaming
    {
        public const string Default = "{COM}_yyyyMMdd_HHmmss";
        public static readonly string[] Presets = { Default, "{COM}_yyyy-MM-dd_HH-mm-ss", "yyyyMMdd_HHmmss" };
        static readonly Regex token = new Regex(@"\{[^{}]*\}|yyyy|MM|dd|HH|mm|ss|fff",RegexOptions.CultureInvariant);
        static readonly Regex device = new Regex(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        public static string Format(string pattern, DateTime when, string port, int baud){
            if(string.IsNullOrWhiteSpace(pattern) || pattern.Length>96)
                throw new FormatException("请输入 1 到 96 个字符。");
            var fmt=pattern.Trim();
            if(fmt.EndsWith(".log",StringComparison.OrdinalIgnoreCase))
                fmt=fmt.Substring(0,fmt.Length-4);
            string stem=token.Replace(fmt,delegate(Match m){
                string key=m.Value;
                if(key=="{COM}" || key=="{port}")return port;
                if(key=="{baud}")return baud.ToString(CultureInfo.InvariantCulture);
                if(key[0]=='{')throw new FormatException("可用变量为 {COM}、{baud}。");
                return when.ToString(key,CultureInfo.InvariantCulture);
            });
            if(stem.Contains("{") || stem.Contains("}"))throw new FormatException("请检查变量的花括号。");
            if(stem.IndexOfAny(Path.GetInvalidFileNameChars())!=-1)
                throw new FormatException("文件名不能包含 \\ / : * ? \" < > |。");
            if(stem.Length>120 || stem.Trim(' ','.').Length==0 || stem.EndsWith(".") || stem.EndsWith(" ") || device.IsMatch(stem))
                throw new FormatException("该名称无法用作 Windows 文件名。");
            return stem;
        }
        public static string Candidate(string stem,int index){
            return index==1 ? stem : stem+"_"+index.ToString("D2",CultureInfo.InvariantCulture);
        }
        public static string Part(string stem,int part){
            return stem+(part==1?"":"_part"+part.ToString("D3",CultureInfo.InvariantCulture))+".log";
        }
    }
}
