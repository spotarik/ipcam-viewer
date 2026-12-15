// Поворот камери через ONVIF.
using System;
using System.Threading;

// Керування поворотом камери через ONVIF (ContinuousMove / Stop). Команди йдуть в окремому потоці, остання перемагає.
class Ptz : IDisposable
{
    readonly string url, user, pass, host;
    readonly int port;
    string mediaUrl, ptzUrl;
    string profile;
    readonly object gate = new object();
    readonly AutoResetEvent signal = new AutoResetEvent(false);
    double vx, vy; bool moving, dirty, disposed;
    public volatile string LastError;

    public Ptz(Camera cam)
    {
        url = "http://" + cam.Host + ":" + cam.OnvifPort + "/" + cam.OnvifPath.TrimStart('/'); user = cam.User; pass = cam.Password;
        mediaUrl = ptzUrl = url; host = cam.Host; port = cam.OnvifPort;
        var t = new Thread(Loop) { IsBackground = true, Name = "ptz" };
        t.Start();
    }

    // x: вправо +, y: вгору +, у межах -1..1. (0, 0) — зупинка.
    public void Move(double x, double y)
    {
        lock (gate)
        {
            bool stop = Math.Abs(x) < 0.05 && Math.Abs(y) < 0.05;
            if (stop) { if (!moving) return; moving = false; vx = vy = 0; }
            else { moving = true; vx = x; vy = y; }
            dirty = true;
        }
        signal.Set();
    }

    public void Stop() { Move(0, 0); }

    public void Dispose()
    {
        Stop();
        lock (gate) disposed = true;
        signal.Set();
    }

    void Loop()
    {
        bool wasMoving = false;
        while (true)
        {
            // Поки джойстик утримують, повторюємо команду: якщо зупинка загубиться, камера не поїде до упору.
            signal.WaitOne(wasMoving ? 600 : Timeout.Infinite);
            double x, y; bool mv, dis, changed;
            lock (gate) { x = vx; y = vy; mv = moving; dis = disposed; changed = dirty; dirty = false; }
            if (!changed && !mv) { if (dis) return; continue; }
            try
            {
                if (profile == null) profile = FindProfile() ?? "profile_1";
                if (mv)
                    Send("<ContinuousMove xmlns=\"http://www.onvif.org/ver20/ptz/wsdl\"><ProfileToken>" + profile + "</ProfileToken><Velocity><tt:PanTilt x=\""
                        + F(x) + "\" y=\"" + F(y) + "\"/></Velocity><Timeout>PT2S</Timeout></ContinuousMove>");
                else
                    Send("<Stop xmlns=\"http://www.onvif.org/ver20/ptz/wsdl\"><ProfileToken>" + profile + "</ProfileToken><PanTilt>true</PanTilt><Zoom>false</Zoom></Stop>");
                LastError = null;
            }
            catch (Exception ex) { LastError = ex.Message; }
            wasMoving = mv;
            if (dis && !mv) return;
        }
    }

    static string F(double v) { return Math.Max(-1, Math.Min(1, v)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }

    string FindProfile()
    {
        // У Tapo все на одній адресі, у Dahua й Hikvision медіа й поворот — окремі служби: беремо їх адреси з GetCapabilities.
        try
        {
            var caps = Send("<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>All</Category></GetCapabilities>");
            mediaUrl = Detector.XAddr(caps, "Media", host, port) ?? url;
            ptzUrl = Detector.XAddr(caps, "PTZ", host, port) ?? url;
        }
        catch { }
        var r = Onvif.Send(mediaUrl, user, pass, "<GetProfiles xmlns=\"http://www.onvif.org/ver10/media/wsdl\"/>", 3000);
        var m = System.Text.RegularExpressions.Regex.Match(r, "Profiles[^>]*token=\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : null;
    }
    string Send(string body) { return Onvif.Send(ptzUrl, user, pass, body, 3000); }
}

