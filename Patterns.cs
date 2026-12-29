using System;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows;
using System.Globalization;
using System.Linq;

namespace SerialScope {
    public sealed class RuleSpec {
        public string Text="",Color="Accent";
        public bool Regex,MatchCase,Alarm,Mark;
    }
    internal sealed class TextPattern {
        readonly Regex pattern;
        readonly string text;
        readonly StringComparison comparison;
        public string Error;
        public TextPattern(string query,bool expression,bool sensitive,bool whole=false){
            text=query;
            comparison=sensitive?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase;
            if(!expression && !whole)return;
            try{
                var source=expression?query:Regex.Escape(query);
                if(whole)source=@"(?<!\w)(?:"+source+@")(?!\w)";
                pattern=new Regex(source,RegexOptions.CultureInvariant|(sensitive?RegexOptions.None:RegexOptions.IgnoreCase),TimeSpan.FromMilliseconds(20));
            }catch(ArgumentException e){Error=e.Message;}
        }
        public bool IsMatch(string line){
            if(Error!=null || string.IsNullOrEmpty(text))return false;
            if(pattern==null)return line.IndexOf(text,comparison)>=0;
            try{return pattern.IsMatch(line);}
            catch(RegexMatchTimeoutException){Error="匹配耗时过长，已停止本次规则。";return false;}
        }
        public int Locate(string line,int offset,out int length){
            length=0;
            if(Error!=null || string.IsNullOrEmpty(text) || offset>=line.Length)return -1;
            if(pattern==null){length=text.Length;return line.IndexOf(text,offset,comparison);}
            try{
                var match=pattern.Match(line,offset);
                int steps=0;
                while(match.Success && match.Length==0 && steps++<256)match=match.NextMatch();
                if(!match.Success || match.Length==0)return -1;
                length=match.Length;return match.Index;
            }catch(RegexMatchTimeoutException){Error="匹配耗时过长，已停止本次规则。";return -1;}
        }
    }
    internal sealed class HighlightRule {
        public readonly RuleSpec Value;
        public readonly TextPattern Pattern;
        public readonly Brush Custom;
        public readonly string Key;
        public HighlightRule(RuleSpec item){
            Value=item;Pattern=new TextPattern(item.Text,item.Regex,item.MatchCase);
            if(Regex.IsMatch(item.Color??"",@"\A#[0-9a-fA-F]{6}\z")){
                Custom=(Brush)new BrushConverter().ConvertFromString(item.Color);Custom.Freeze();
            }
            Key=new[]{"Accent","Warn","Danger","Info","Hint","Tx","Violet","Sky"}.Contains(item.Color)?item.Color:"Accent";
        }
    }
    internal sealed class Mark {
        public int Page;
        public LogRow Line;
        public override string ToString(){
            string clip=Line.Message.Length>175?Line.Message.Substring(0,175)+"…":Line.Message;
            return Line.Number+"    "+Line.Stamp+"   "+clip;
        }
    }
}
