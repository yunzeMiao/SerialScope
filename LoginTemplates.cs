using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SerialScope {
    public sealed class LoginTemplate {
        public string Name="",User="",Identity="",Certificate="";
        public void Validate(){
            if(string.IsNullOrWhiteSpace(Name) || Name.Length>48 || Name.Any(char.IsControl))throw new FormatException("请填写模板名称。");
            if(string.IsNullOrWhiteSpace(User) && string.IsNullOrWhiteSpace(Identity) && string.IsNullOrWhiteSpace(Certificate))
                throw new FormatException("请至少填写用户名或选择一个密钥文件。");
            var e=new Endpoint{Host="localhost",User=User,Identity=Identity,Certificate=Certificate};
            e.Validate(false);
        }
        public void Fill(Endpoint e){e.User=User;e.Identity=Identity;e.Certificate=Certificate;}
    }
    internal sealed partial class ConsoleWindow {
        void LoginPicker(ToolDialog dialog,Button anchor,TextBox user,TextBox identity,TextBox certificate,StackPanel advanced){
            var m=Popup(anchor);m.MaxHeight=Math.Min(430,SystemParameters.WorkArea.Height-100);
            var remove=ActionItem("移除模板",null);
            foreach(var entry in preferences.Logins.OrderBy(x=>x.Name)){
                var item=new MenuItem{Header=new TextBlock{Text=entry.Name+"    ·    "+(entry.User==""?"默认用户":entry.User)}};
                item.ToolTip=string.Join("\n",new[]{entry.Identity,entry.Certificate}.Where(x=>!string.IsNullOrEmpty(x)));
                item.Click+=delegate{
                    user.Text=entry.User;identity.Text=entry.Identity;certificate.Text=entry.Certificate??"";
                    if(certificate.Text!="")advanced.Visibility=Visibility.Visible;
                    dialog.Problem("");
                };
                m.Items.Add(item);
                var del=new MenuItem{Header=new TextBlock{Text=entry.Name}};
                del.Click+=delegate{
                    if(MessageBox.Show(dialog.Dialog,"移除「"+entry.Name+"」登录模板？已保存会话和密钥文件保持原样。","移除模板",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes){
                        preferences.Logins.Remove(entry);SaveTools();
                    }
                };
                remove.Items.Add(del);
            }
            if(preferences.Logins.Count>0){
                AddLine(m);
                m.Items.Add(ActionItem("清空登录字段",delegate{user.Clear();identity.Clear();certificate.Clear();}));
            }
            m.Items.Add(ActionItem("将当前登录信息保存为模板…",delegate{
                var d=new ToolDialog(this,"登录模板","仅在本机保存用户名、私钥路径和证书路径。模板用于快速填充，修改模板不会改变已保存会话。",480,620,dialog.Dialog);
                var title=Field(d.Body,"模板名称","",48);
                Info(d.Body,"用户名    "+(user.Text.Trim()==""?"默认":user.Text.Trim()));
                Info(d.Body,"私钥    "+(identity.Text.Trim()==""?"系统默认":identity.Text.Trim()));
                if(certificate.Text.Trim()!="")Info(d.Body,"证书    "+certificate.Text.Trim());
                d.Buttons("保存",delegate{
                    try{
                        var entry=new LoginTemplate{Name=title.Text.Trim(),User=user.Text.Trim(),Identity=identity.Text.Trim(),Certificate=certificate.Text.Trim()};
                        entry.Validate();
                        var old=preferences.Logins.FirstOrDefault(x=>x.Name.Equals(entry.Name,StringComparison.OrdinalIgnoreCase));
                        if(old!=null){
                            if(MessageBox.Show(d.Dialog,"替换同名登录模板？","保存模板",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                            preferences.Logins.Remove(old);
                        }
                        if(preferences.Logins.Count>=80)throw new FormatException("最多可保存 80 份模板。");
                        preferences.Logins.Add(entry);SaveTools();d.Finish();
                    }catch(Exception ex){d.Problem(ex.Message);}
                });
                d.Primary.IsDefault=true;d.Display(title);
            }));
            if(remove.Items.Count>0)m.Items.Add(remove);
            MenuOpen(m);
        }
    }
}
