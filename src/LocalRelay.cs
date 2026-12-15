// Відео з карти пам'яті для VLC через http://127.0.0.1.
// Камера віддає запис рівно в реальному часі. Якщо давати його VLC через «свої» функції читання,
// VLC вважає джерело файлом, який можна читати з будь-якою швидкістю, і після кількох секунд
// картинка застигає. Як мережевий потік VLC вирівнює годинник і буферизує, тож відео йде рівно.
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

sealed class LocalRelay : IDisposable
{
    readonly TcpListener listener;
    readonly TapoStream stream;
    volatile bool closed;
    TcpClient current;
    public readonly string Url;

    public LocalRelay(TapoStream stream)
    {
        this.stream = stream;
        listener = new TcpListener(IPAddress.Loopback, 0); // лише цей комп'ютер
        listener.Start();
        Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/sd.ts";
        new Thread(Serve) { IsBackground = true, Name = "sd-relay" }.Start();
    }

    void Serve()
    {
        try
        {
            while (!closed)
            {
                var c = listener.AcceptTcpClient();
                if (closed) { c.Close(); break; }
                var old = current; current = c;
                if (old != null) try { old.Close(); } catch { }
                new Thread(() => Send(c)) { IsBackground = true, Name = "sd-relay-send" }.Start();
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    void Send(TcpClient c)
    {
        try
        {
            c.NoDelay = true;
            var ns = c.GetStream();
            // Запит VLC: читаємо заголовки до порожнього рядка.
            int state = 0;
            while (state < 4)
            {
                int b = ns.ReadByte();
                if (b < 0) return;
                state = (b == '\r' && (state == 0 || state == 2)) || (b == '\n' && (state == 1 || state == 3)) ? state + 1 : 0;
            }
            var h = Encoding.ASCII.GetBytes("HTTP/1.0 200 OK\r\nContent-Type: video/mp2t\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n");
            ns.Write(h, 0, h.Length);
            var buf = new byte[1 << 16];
            var reader = new TsAudioReader(stream); // звук камери — у формат, який розуміє VLC (див. TsAudio.cs)
            while (!closed && current == c)
            {
                int n = reader.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                ns.Write(buf, 0, n);
            }
        }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally { try { c.Close(); } catch { } }
    }

    public void Dispose()
    {
        closed = true;
        try { listener.Stop(); } catch { }
        var c = current; if (c != null) try { c.Close(); } catch { }
    }
}
