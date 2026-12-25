using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace EveOPreview.Intel;

public sealed class IntelVoice : IDisposable
{
    private readonly Dictionary<string,(int Level,int Jumps,DateTimeOffset At)> _spoken = new();
    private bool _sim;
    private dynamic _speaker;
    public string Error { get; private set; } = "";

    public string Next(IntelFrame frame,IntelOptions options,DateTimeOffset now)
    {
        if (_sim != frame.Simulation) { _spoken.Clear(); _sim = frame.Simulation; }
        var eligible = frame.Pilots.Where(p=>p.System.Length > 0 && (!options.OnlyActive || p.Active))
            .Select(p=>p.System).Distinct().ToHashSet();
        var active = frame.Threats.Where(pair=>eligible.Contains(pair.Key) && pair.Value.FirstOrDefault()?.Level >= 2)
            .OrderByDescending(pair=>pair.Value[0].Level).ThenBy(pair=>pair.Value[0].Jumps).ToArray();
        bool clear = false;
        foreach (string system in _spoken.Keys.ToArray())
        {
            if (active.Any(pair=>pair.Key == system)) continue;
            if (eligible.Contains(system) && frame.Cleared.Contains(system)) clear = true;
            _spoken.Remove(system);
        }
        if (!frame.Healthy || !options.Enabled || !options.Voice) { _spoken.Clear(); return ""; }
        string message = "";
        foreach (var (system, threats) in active)
        {
            var t = threats[0];
            if (_spoken.TryGetValue(system,out var prior) && t.Level <= prior.Level && t.Jumps >= prior.Jumps &&
                (options.Cooldown <= 0 || (now-prior.At).TotalSeconds < options.Cooldown)) continue;
            _spoken[system] = (t.Level,t.Jumps,now);
            if (message != "") { message += $"。{system}，{t.Jumps}跳"; continue; }
            string distance = t.Jumps switch { 0=>"紧急，本星系发现敌情",1=>"警告，隔壁发现敌对",_=>$"注意，距离{t.Jumps}跳发现敌情" };
            string movement = t.Trend == 1 ? (t.Report.Target.Length>0 ? "，正在靠近" : "，疑似舰队靠近") : "";
            message = (frame.Simulation ? "模拟。" : "") + (eligible.Count > 1 ? system + "。" : "") +
                distance + (t.Report.Count >=5 ? $"，至少{t.Report.Count}人" : "") + movement;
        }
        return message.Length > 0 ? message : clear && options.ClearVoice && active.Length == 0 ? "收到离开星系报告，请留意后续动向" : "";
    }
    public void Update(IntelFrame frame, IntelOptions options,DateTimeOffset now)
    {
        bool previous = _spoken.Count>0;
        var text = Next(frame,options,now);
        if (previous && _spoken.Count==0 && text=="" && _speaker!=null)
        {
            try { _speaker.Speak("",3); } catch (COMException) { Error = "系统语音不可用"; }
        }
        if (text != "") Speak(text,options.Volume);
    }
    public void Test(int volume) => Speak("语音测试。注意，三跳发现敌情。",volume);
    private void Speak(string text,int volume)
    {
        try
        {
            if (_speaker == null)
            {
                _speaker = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice",true));
                dynamic voices = _speaker.GetVoices("Language=804","");
                if (voices.Count > 0) _speaker.Voice = voices.Item(0);
                else Error = "未找到简体中文 SAPI 语音，使用系统默认语音";
            }
            _speaker.Volume = Math.Clamp(volume,0,100);
            _speaker.Speak(text,19); // Async, purge stale alerts and treat as plain text.
        }
        catch (Exception) { Error = "系统语音不可用，请检查 Windows SAPI"; }
    }
    public void Dispose()
    {
        if (_speaker != null)
        {
            try { _speaker.Speak("",3); Marshal.FinalReleaseComObject((object)_speaker); } catch (COMException) { }
            _speaker = null;
        }
    }
}
