using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace EdgeClash
{
public class NodeRow: INotifyPropertyChanged
{
public string Group { get; set;} = "";
public string Name { get; set;} = "";
public string Type { get; set;} = "";
public string Port { get; set;} = "";
public string Cipher =>
Type is "Selector" or "URLTest" or "Fallback" or "LoadBalance"? "": "none";
private bool _active;
public bool Active
{
get => _active;
set { _active = value; OnChanged(); OnChanged(nameof(DisplayName));}
}
public string DisplayName => Active? "● " + Name: Name;
private string _delayText = "";
public string DelayText
{
get => _delayText;
set { _delayText = value; OnChanged();}
}
public event PropertyChangedEventHandler? PropertyChanged;
private void OnChanged([CallerMemberName] string? n = null) =>
PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class MainWindow: Window
{
private const string KernelName = "mihomo-windows-amd64-v1.exe";
private const string ProxyAddr = "127.0.0.1:7890";
private const string ApiBase = "http://127.0.0.1:19090";

private readonly string _exeDir = AppContext.BaseDirectory;
private readonly ObservableCollection<NodeRow> _rows = new();
private readonly List<string> _logLines = new();
private Process? _kernel;
private bool _proxyOn;
private bool _testing;
private (bool Enable, string? Server)? _savedSysProxy;
private bool _suppress;
private List<string> _groups = new();
private Dictionary<string, string> _groupNow = new();
private Dictionary<string, List<string>> _groupAll = new();
private Dictionary<string, string> _proxyTypes = new();
private readonly Dictionary<string, int> _delays = new();
private string _curTag = "所有";
private static readonly string[] ModeNames = { "规则", "全局", "直连"};
private static readonly string[] ModeValues = { "rule", "global", "direct"};

[DllImport("wininet.dll", SetLastError = true)]
private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

public MainWindow()
{
InitializeComponent();
grid.ItemsSource = _rows;
_suppress = true;
cmbMode.SelectedIndex = 0;
_suppress = false;
txtUrl.Text = LoadUrl();
Log("就绪。顺序：粘贴订阅链接 → 更新订阅 → 开底部系统代理。双击服务器切换。");
if (txtUrl.Text == "") Log("还没有订阅链接，先粘贴面板复制的 Clash 订阅。");
}

// ---------- 日志 / 状态 ----------
private void Log(string s)
{
Dispatcher.Invoke(() =>
{
_logLines.Add(DateTime.Now.ToString("HH:mm:ss") + " " + s);
if (_logLines.Count > 1000) _logLines.RemoveRange(0, _logLines.Count - 1000);
if (chkAutoRefresh.IsChecked == true)
{
txtLog.Text = string.Join("\r\n", _logLines);
txtLog.ScrollToEnd();
}
});
}

private void SetKernelStatus(bool running)
{
Dispatcher.Invoke(() =>
{
txtKernelStatus.Text = running? "内核：运行中": "内核：已停止";
txtServerBtn.Text = running? "■ 服务器": "▶ 服务器";
});
}

// ---------- 订阅链接记忆 ----------
private string IniPath => Path.Combine(_exeDir, "gui.ini");
private string LoadUrl()
{
try
{
foreach (var line in File.ReadAllLines(IniPath))
if (line.StartsWith("url=")) return line.Substring(4).Trim();
}
catch {}
return "";
}
private void SaveUrl(string u)
{
try { File.WriteAllText(IniPath, "url=" + u + "\r\n");} catch {}
}

// ---------- 订阅下载：直连 → 10809 → 7890 ----------
private async Task DownloadSubAsync()
{
string u = txtUrl.Text.Trim();
if (u == "")
{
MessageBox.Show("先粘贴订阅链接", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
return;
}
SaveUrl(u);
var attempts = new (string Name, string? Proxy)[]
{
("直连", null),
("代理 127.0.0.1:10809（v2rayN）", "http://127.0.0.1:10809"),
("代理 127.0.0.1:7890（mihomo）", "http://127.0.0.1:7890"),
};
string? body = null;
foreach (var a in attempts)
{
Log($"正在下载订阅（{a.Name}）…");
try
{
var handler = new HttpClientHandler { UseProxy = a.Proxy!= null};
if (a.Proxy!= null) handler.Proxy = new WebProxy(a.Proxy);
using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15)};
client.DefaultRequestHeaders.UserAgent.ParseAdd(
"Mozilla/5.0 (Windows NT 6.1; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/109.0 Safari/537.36");
using var resp = await client.GetAsync(u);
if (!resp.IsSuccessStatusCode)
{
Log($"{a.Name}下载失败：服务器返回 {(int)resp.StatusCode}");
continue;
}
body = await resp.Content.ReadAsStringAsync();
Log(a.Name + "下载成功。");
break;
}
catch (Exception ex)
{
Log($"{a.Name}下载失败：{ex.Message}");
}
}
if (body == null)
{
Log("订阅下载失败：直连和两个代理都没通。先开 v2rayN 再点更新订阅。");
return;
}
var (fixedText, notes) = ConfigFix.Fix(body);
foreach (var n in notes) Log(n);
try
{
File.WriteAllText(Path.Combine(_exeDir, "config.yaml"), fixedText, new UTF8Encoding(false));
}
catch (Exception ex)
{
Log("保存失败：" + ex.Message);
return;
}
Log($"订阅下载完成，config.yaml 共 {Encoding.UTF8.GetByteCount(fixedText) / 1024} KB。");
if (_kernel!= null)
{
Log("重启内核加载新订阅…");
StopKernel();
await Task.Delay(600);
}
StartKernel();
}

// ---------- 内核启停 ----------
private bool PortBusy()
{
try
{
var ln = new TcpListener(IPAddress.Loopback, 7890);
ln.Start();
ln.Stop();
return false;
}
catch { return true;}
}

private void StartKernel()
{
if (_kernel!= null) { Log("内核已经在跑了"); return;}
string cfg = Path.Combine(_exeDir, "config.yaml");
if (!File.Exists(cfg))
{
MessageBox.Show("还没有 config.yaml，先粘贴订阅链接点更新订阅", "提示",
MessageBoxButton.OK, MessageBoxImage.Information);
return;
}
string kernel = Path.Combine(_exeDir, KernelName);
if (!File.Exists(kernel))
{
MessageBox.Show("找不到内核 " + KernelName + "，请确认它和本程序在同一文件夹", "提示",
MessageBoxButton.OK, MessageBoxImage.Error);
return;
}
if (PortBusy())
{
MessageBox.Show("7890 端口被占了，先关掉其他内核再启动", "提示",
MessageBoxButton.OK, MessageBoxImage.Warning);
return;
}
try
{
string raw = File.ReadAllText(cfg);
var (fixedText, notes) = ConfigFix.Fix(raw);
if (raw!= fixedText)
{
File.WriteAllText(cfg, fixedText, new UTF8Encoding(false));
foreach (var n in notes) Log(n);
}
}
catch {}

var psi = new ProcessStartInfo
{
FileName = kernel,
Arguments = "-d .",
WorkingDirectory = _exeDir,
UseShellExecute = false,
CreateNoWindow = true,
RedirectStandardOutput = true,
RedirectStandardError = true,
StandardOutputEncoding = Encoding.UTF8,
StandardErrorEncoding = Encoding.UTF8,
};
var proc = new Process { StartInfo = psi, EnableRaisingEvents = true};
proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log(e.Data.Trim());};
proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log(e.Data.Trim());};
proc.Exited += (_, _) =>
{
if (_kernel == proc) _kernel = null;
SetKernelStatus(false);
Log("内核已退出");
};
try
{
proc.Start();
proc.BeginOutputReadLine();
proc.BeginErrorReadLine();
}
catch (Exception ex)
{
Log("启动失败：" + ex.Message);
return;
}
_kernel = proc;
SetKernelStatus(true);
Log("内核已启动，代理端口 7890");
_ = WaitApiAsync();
}

private async Task WaitApiAsync()
{
Log("正在等内核控制接口 19090 起来…");
string reason = "";
for (int i = 1; i <= 30; i++)
{
await Task.Delay(1000);
if (_kernel == null)
{
Log("内核已退出，服务器列表没刷出来，看上面内核报错");
return;
}
var (ok, why) = await RefreshGroupsAsync();
if (ok)
{
await SyncModeAsync();
return;
}
reason = why;
if (i % 5 == 0 && i < 30) Log($"还在等控制接口…已等 {i} 秒（{reason}）");
}
Log("服务器列表没刷出来：等了 30 秒控制接口还没好。最后一次错误：" + reason);
}

private void StopKernel()
{
var proc = _kernel;
_kernel = null;
if (proc!= null)
{
try { if (!proc.HasExited) proc.Kill();} catch {}
Log("内核已停止");
}
SetKernelStatus(false);
}

// ---------- 系统代理 ----------
private void SetSystemProxy(bool on)
{
try
{
using var key = Registry.CurrentUser.OpenSubKey(
@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true);
if (key == null) { Log("改系统代理失败：打不开注册表"); return;}
if (on)
{
key.SetValue("ProxyServer", ProxyAddr);
key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
}
else
{
key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
}
InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); // SETTINGS_CHANGED
InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); // REFRESH
_proxyOn = on;
Log(on? "系统代理已开启：" + ProxyAddr: "系统代理已关闭");
Dispatcher.Invoke(() =>
{
_suppress = true;
chkProxy.IsChecked = on;
_suppress = false;
});
}
catch (Exception ex)
{
Log("改系统代理失败：" + ex.Message);
}
}


// ---------- 测速脱离 v2rayN ----------
// 系统代理若指向 v2rayN(10809)等非本程序端口，测速请求/链路会被它污染，
// 测出的是绕 v2rayN 的假延迟。测速前临时关系统代理，测完原样恢复。
private (bool Enable, string? Server) ReadSystemProxy()
{
try
{
using var key = Registry.CurrentUser.OpenSubKey(
@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false);
if (key == null) return (false, null);
bool en = Convert.ToInt32(key.GetValue("ProxyEnable", 0)) != 0;
string? server = key.GetValue("ProxyServer") as string;
return (en, server);
}
catch { return (false, null);}
}

private void WriteSystemProxy(bool enable, string? server)
{
using var key = Registry.CurrentUser.OpenSubKey(
@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true);
if (key == null) return;
if (server != null) key.SetValue("ProxyServer", server);
key.SetValue("ProxyEnable", enable? 1: 0, RegistryValueKind.DWord);
InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
}

private void DetachSystemProxyForTest()
{
var cur = ReadSystemProxy();
_savedSysProxy = null;
if (!cur.Enable) return;
if (cur.Server != null && cur.Server.Contains("7890")) return; // 本程序自己的代理，不动
_savedSysProxy = cur;
try
{
WriteSystemProxy(false, cur.Server);
Log($"已临时脱离 v2rayN 测速（原系统代理 {cur.Server}，测完自动恢复）");
}
catch (Exception ex) { Log("临时关系统代理失败：" + ex.Message); _savedSysProxy = null;}
}

private void RestoreSystemProxyAfterTest()
{
if (_savedSysProxy == null) return;
var saved = _savedSysProxy.Value;
_savedSysProxy = null;
try
{
WriteSystemProxy(saved.Enable, saved.Server);
Log($"系统代理已恢复：{saved.Server}");
}
catch (Exception ex) { Log("恢复系统代理失败：" + ex.Message);}
}

private static HttpClient ApiClient(int timeoutSec) =>
new HttpClient(new HttpClientHandler { UseProxy = false })
{ Timeout = TimeSpan.FromSeconds(timeoutSec)};

// ---------- API：分组/节点 ----------
private async Task<(bool, string)> RefreshGroupsAsync()
{
try
{
using var client = ApiClient(3);
using var resp = await client.GetAsync(ApiBase + "/proxies");
if (!resp.IsSuccessStatusCode)
return (false, $"控制接口返回 HTTP {(int)resp.StatusCode}");
string json = await resp.Content.ReadAsStringAsync();
using var doc = JsonDocument.Parse(json);
var names = new List<string>();
var now = new Dictionary<string, string>();
var all = new Dictionary<string, List<string>>();
var types = new Dictionary<string, string>();
foreach (var p in doc.RootElement.GetProperty("proxies").EnumerateObject())
{
string type = p.Value.TryGetProperty("type", out var t)? t.GetString()?? "": "";
types[p.Name] = type;
if (type == "Selector" && p.Value.TryGetProperty("all", out var allEl) &&
allEl.ValueKind == JsonValueKind.Array && allEl.GetArrayLength() > 0)
{
names.Add(p.Name);
now[p.Name] = p.Value.TryGetProperty("now", out var n)? n.GetString()?? "": "";
all[p.Name] = allEl.EnumerateArray().Select(e => e.GetString()?? "").ToList();
}
}
if (names.Count == 0)
return (false, "控制接口通了，但配置里没有可选分组（proxy-groups 为空？）");
var priority = new Dictionary<string, int>
{
["一键连接"] = 0, ["家宽出口"] = 1, ["机房出口"] = 2, ["家宽自动"] = 3, ["机房前置"] = 4
};
names.Sort((x, y) =>
{
bool ox = priority.TryGetValue(x, out int px), oy = priority.TryGetValue(y, out int py);
if (ox && oy) return px.CompareTo(py);
if (ox) return -1;
if (oy) return 1;
return string.Compare(x, y, StringComparison.Ordinal);
});
_groups = names; _groupNow = now; _groupAll = all; _proxyTypes = types;
if (_curTag!= "所有" &&!names.Contains(_curTag)) _curTag = "所有";
Dispatcher.Invoke(() => { RebuildTags(); RebuildRows(); UpdateServerLabel();});
Log($"服务器列表已刷新，共 {names.Count} 个分组");
return (true, "");
}
catch (Exception ex)
{
return (false, "连不上 19090：" + ex.Message);
}
}

private void RebuildTags()
{
tagPanel.Children.Clear();
var tags = new List<string> { "所有"};
tags.AddRange(_groups);
foreach (var tag in tags)
{
var btn = new Button
{
Content = tag == _curTag? "": tag,
Margin = new Thickness(2),
Padding = new Thickness(14, 4, 14, 4),
FontWeight = tag == _curTag? FontWeights.Bold: FontWeights.Normal,
Foreground = tag == _curTag
? new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00))
: (Brush)FindResource("MaterialDesignBody"),
};
string captured = tag;
btn.Click += (_, _) => { _curTag = captured; RebuildTags(); RebuildRows();};
tagPanel.Children.Add(btn);
}
if (_groups.Count == 0)
tagPanel.Children.Add(new TextBlock
{
Text = "（启动内核后这里显示分组）",
Margin = new Thickness(8, 4, 0, 4),
VerticalAlignment = VerticalAlignment.Center
});
}

private void RebuildRows()
{
string filter = txtFilter.Text.Trim().ToLowerInvariant();
_rows.Clear();
foreach (var g in _groups)
{
if (_curTag!= "所有" && g!= _curTag) continue;
foreach (var n in _groupAll[g])
{
string type = _proxyTypes.TryGetValue(n, out var t)? t: "";
if (filter!= "" &&
!n.ToLowerInvariant().Contains(filter) &&
!g.ToLowerInvariant().Contains(filter) &&
!type.ToLowerInvariant().Contains(filter))
continue;
var row = new NodeRow
{
Group = g,
Name = n,
Type = type,
Active = _groupNow.TryGetValue(g, out var now) && now == n,
};
if (_delays.TryGetValue(g + "\0" + n, out int d))
row.DelayText = d == -1? "超时": d < 0? "失败": d + " ms";
_rows.Add(row);
}
}
}

private void UpdateServerLabel()
{
txtCurrentServer.Text = _groupNow.TryGetValue("一键连接", out var cur) && cur!= ""
? "服务器：" + cur
: "服务器：未连接";
}

private NodeRow? SelectedRow() => grid.SelectedItem as NodeRow;

private async Task ActivateRowAsync(NodeRow r)
{
try
{
using var client = ApiClient(5);
var body = new StringContent(
JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = r.Name}),
Encoding.UTF8, "application/json");
using var resp = await client.PutAsync(
ApiBase + "/proxies/" + Uri.EscapeDataString(r.Group), body);
if (resp.IsSuccessStatusCode)
{
_groupNow[r.Group] = r.Name;
Log($"已设为活动服务器：{r.Group} → {r.Name}");
Dispatcher.Invoke(() => { RebuildRows(); UpdateServerLabel();});
}
else Log($"切换失败：服务器返回 {(int)resp.StatusCode}");
}
catch (Exception ex)
{
Log("切换失败：" + ex.Message);
}
}

// 单次真连接测速：经节点请求 generate_204，返回毫秒；-1 超时，-2 失败。
private async Task<int> MeasureOnceAsync(string name)
{
string u = ApiBase + "/proxies/" + Uri.EscapeDataString(name) +
"/delay?timeout=15000&url=" +
Uri.EscapeDataString("http://www.gstatic.com/generate_204");
using var client = ApiClient(20);
using var resp = await client.GetAsync(u);
string json = await resp.Content.ReadAsStringAsync();
using var doc = JsonDocument.Parse(json);
if (doc.RootElement.TryGetProperty("delay", out var delayEl) &&
delayEl.TryGetInt32(out int dv) && dv > 0)
return dv;
if (json.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
json.Contains("deadline", StringComparison.OrdinalIgnoreCase))
return -1;
return -2;
}

private async Task TestDelayAsync(NodeRow r, SemaphoreSlim? sem)
{
if (sem!= null) await sem.WaitAsync();
try
{
int d;
try { d = await MeasureOnceAsync(r.Name); }
catch { d = -1; }
// 首测含冷连接握手、且批量测速时互相挤带宽，数字容易虚高到上千。
// 超过 800ms 或没测出的，热连接再测一次，取两次里小的那个。
if (d < 0 || d > 800)
{
try
{
int d2 = await MeasureOnceAsync(r.Name);
if (d2 > 0 && (d < 0 || d2 < d)) d = d2;
}
catch { /* 复测失败就保留首测结果 */ }
}
// 同一节点可能出现在多个分组里，延迟同步到所有分组，免得重复测。
lock (_delays)
{
foreach (var g in _groups)
if (_groupAll.TryGetValue(g, out var names) && names.Contains(r.Name))
_delays[g + "\0" + r.Name] = d;
_delays[r.Group + "\0" + r.Name] = d;
}
Dispatcher.Invoke(() =>
{
foreach (var row in _rows)
if (row.Name == r.Name)
row.DelayText = d == -1? "超时": d < 0? "失败": d + " ms";
});
}
finally { sem?.Release();}
}

// ---------- 路由模式 ----------
private async Task SyncModeAsync()
{
try
{
using var client = ApiClient(3);
string json = await client.GetStringAsync(ApiBase + "/configs");
using var doc = JsonDocument.Parse(json);
string mode = doc.RootElement.TryGetProperty("mode", out var m)? m.GetString()?? "": "";
int i = Array.FindIndex(ModeValues, v => string.Equals(v, mode, StringComparison.OrdinalIgnoreCase));
if (i >= 0)
Dispatcher.Invoke(() =>
{
_suppress = true;
cmbMode.SelectedIndex = i;
_suppress = false;
});
}
catch {}
}

// ---------- 事件 ----------
private void BtnServer_Click(object sender, RoutedEventArgs e)
{
if (_kernel!= null) StopKernel();
else StartKernel();
}
private async void BtnUpdateSub_Click(object sender, RoutedEventArgs e) => await DownloadSubAsync();
private async void BtnRestart_Click(object sender, RoutedEventArgs e)
{
if (_kernel!= null) { StopKernel(); await Task.Delay(600);}
StartKernel();
}
private void BtnSetting_Click(object sender, RoutedEventArgs e) =>
MessageBox.Show("订阅链接在主界面粘贴；系统代理和路由模式在底部状态栏。", "设置");
private void BtnUpdate_Click(object sender, RoutedEventArgs e) =>
MessageBox.Show("当前版本 1.0（WPF 版），内核 mihomo v1。", "检查更新");
private void BtnHelp_Click(object sender, RoutedEventArgs e) =>
MessageBox.Show("顺序：粘贴订阅链接 → 更新订阅 → 开底部系统代理。\n双击服务器切换，测速按钮批量测延迟。", "帮助");
private void BtnAbout_Click(object sender, RoutedEventArgs e) =>
new AboutWindow { Owner = this }.ShowDialog();
private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
private void BtnAdd_Click(object sender, RoutedEventArgs e)
{
if (Clipboard.ContainsText())
{
string t = Clipboard.GetText().Trim();
if (t.StartsWith("http")) { txtUrl.Text = t; Log("已粘贴订阅链接，点更新订阅"); return;}
}
txtUrl.Focus();
Log("把订阅链接粘贴到上面的输入框，再点更新订阅");
}
private async void BtnTestAll_Click(object sender, RoutedEventArgs e)
{
if (_kernel == null)
{
MessageBox.Show("先启动内核再测速", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
return;
}
// 同名节点在多个分组里只测一次；并发压到 3，
// 免得十条冷连接同时挤一条宽带、把延迟测虚高。
var rows = _rows.GroupBy(r => r.Name).Select(g => g.First()).ToList();
if (rows.Count == 0) { Log("列表是空的，没什么可测的"); return;}
if (_testing) { Log("正在测速，等这轮测完"); return;}
_testing = true;
DetachSystemProxyForTest();
try
{
Log($"开始测速，共 {rows.Count} 个（并发 3，慢的自动复测取小，每个最多等 15 秒）…");
using var sem = new SemaphoreSlim(3);
await Task.WhenAll(rows.Select(r => TestDelayAsync(r, sem)));
Log("测速完成（真连接延迟，未经 v2rayN）");
}
finally
{
RestoreSystemProxyAfterTest();
_testing = false;
}
}
private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
{
var (ok, why) = await RefreshGroupsAsync();
if (!ok) Log("刷新失败：" + why);
}
private void TxtFilter_TextChanged(object sender, TextChangedEventArgs e) => RebuildRows();
private async void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
{
if (SelectedRow() is NodeRow r) await ActivateRowAsync(r);
}
private async void MenuActivate_Click(object sender, RoutedEventArgs e)
{
if (SelectedRow() is NodeRow r) await ActivateRowAsync(r);
else Log("先在列表里选一个服务器");
}
private async void MenuTest_Click(object sender, RoutedEventArgs e)
{
if (SelectedRow() is not NodeRow r) return;
if (_testing) { Log("正在测速，等这轮测完"); return;}
_testing = true;
DetachSystemProxyForTest();
try { await TestDelayAsync(r, null);}
finally { RestoreSystemProxyAfterTest(); _testing = false;}
}
private void MenuCopyName_Click(object sender, RoutedEventArgs e)
{
if (SelectedRow() is NodeRow r)
{
Clipboard.SetText(r.Name);
Log("已复制名称：" + r.Name);
}
}
private void ChkProxy_Changed(object sender, RoutedEventArgs e)
{
if (_suppress) return;
SetSystemProxy(chkProxy.IsChecked == true);
}
private async void CmbMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
{
if (_suppress) return;
int i = cmbMode.SelectedIndex;
if (i < 0 || i >= ModeValues.Length) return;
try
{
using var client = ApiClient(5);
var body = new StringContent(
JsonSerializer.Serialize(new Dictionary<string, string> { ["mode"] = ModeValues[i]}),
Encoding.UTF8, "application/json");
using var req = new HttpRequestMessage(new HttpMethod("PATCH"), ApiBase + "/configs") { Content = body};
using var resp = await client.SendAsync(req);
Log("路由模式：" + ModeNames[i]);
}
catch
{
Log("切路由模式失败：内核没启动？");
}
}
private void Window_Closing(object? sender, CancelEventArgs e)
{
if (_proxyOn) SetSystemProxy(false);
StopKernel();
}
}
}
