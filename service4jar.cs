// service4jar.cs - универсальная обёртка "jar как служба Windows".
// Сборка: см. Manage-JarService.ps1 -Action build
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace service4jarrapper
{
    // ---------------------------------------------------------------- конфиг
    internal sealed class Config
    {
        public string Java = "java.exe";
        public string Jar = "";
        public string WorkDir = "";
        public string JvmArgs = "";
        public string AppArgs = "";
        public string LogFile = "";
        public long LogMaxBytes = 10485760L;
        public int LogKeep = 5;
        public int StopTimeoutSec = 30;
        public string ShutdownUrl = "";
        public int RestartDelaySec = 5;
        public int RestartMaxInWindow = 5;
        public int RestartWindowMin = 10;
        public readonly List<KeyValuePair<string, string>> Env = new List<KeyValuePair<string, string>>();

        public static Config Load(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException("path");
            if (!File.Exists(path)) throw new FileNotFoundException("конфиг не найден: " + path, path);

            Config c = new Config();
            string[] lines = File.ReadAllLines(path, new UTF8Encoding(false));
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;   // только целые строки-комментарии
                int eq = line.IndexOf('=');
                if (eq <= 0) throw new FormatException(string.Format("{0}:{1}: ожидается key=value", path, i + 1));
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();

                switch (key.ToLowerInvariant())
                {
                    case "java":                 c.Java = val; break;
                    case "jar":                  c.Jar = val; break;
                    case "workdir":              c.WorkDir = val; break;
                    case "jvmargs":              c.JvmArgs = val; break;
                    case "appargs":              c.AppArgs = val; break;
                    case "log":                  c.LogFile = val; break;
                    case "log.maxbytes":         c.LogMaxBytes = long.Parse(val, CultureInfo.InvariantCulture); break;
                    case "log.keep":             c.LogKeep = int.Parse(val, CultureInfo.InvariantCulture); break;
                    case "stop.timeoutsec":      c.StopTimeoutSec = int.Parse(val, CultureInfo.InvariantCulture); break;
                    case "stop.url":             c.ShutdownUrl = val; break;
                    case "restart.delaysec":     c.RestartDelaySec = int.Parse(val, CultureInfo.InvariantCulture); break;
                    case "restart.maxinwindow":  c.RestartMaxInWindow = int.Parse(val, CultureInfo.InvariantCulture); break;
                    case "restart.windowmin":    c.RestartWindowMin = int.Parse(val, CultureInfo.InvariantCulture); break;
                    default:
                        if (key.Length > 4 && key.Substring(0, 4).Equals("env.", StringComparison.OrdinalIgnoreCase))
                            c.Env.Add(new KeyValuePair<string, string>(key.Substring(4), val));
                        else
                            throw new FormatException(string.Format("{0}:{1}: неизвестный ключ '{2}'", path, i + 1, key));
                        break;
                }
            }

            if (c.Jar.Length == 0) throw new FormatException("в конфиге отсутствует обязательный ключ 'jar'");
            if (c.WorkDir.Length == 0) c.WorkDir = Path.GetDirectoryName(Path.GetFullPath(c.Jar));
            if (c.LogFile.Length == 0) c.LogFile = Path.Combine(c.WorkDir, "service4jar.log");
            return c;
        }
    }

    // -------------------------------------------------------- лог с ротацией
    internal sealed class RotatingLog
    {
        private readonly string _path;
        private readonly long _maxBytes;
        private readonly int _keep;
        private readonly object _sync = new object();
        private FileStream _fs;
        private StreamWriter _sw;

        public RotatingLog(string path, long maxBytes, int keep)
        {
            _path = path;
            _maxBytes = Math.Max(1024L, maxBytes);
            _keep = Math.Max(0, keep);
        }

        public void Write(string text)
        {
            lock (_sync)
            {
                try
                {
                    if (_sw == null) Open();
                    _sw.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + text);
                    if (_fs.Length >= _maxBytes) Rotate();
                }
                catch
                {
                    // проблемы с диском не должны ронять службу
                    try { if (_sw != null) _sw.Dispose(); } catch { }
                    _sw = null; _fs = null;
                }
            }
        }

        private void Open()
        {
            string dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            _fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _sw = new StreamWriter(_fs, new UTF8Encoding(false));
            _sw.AutoFlush = true;
        }

        private void Rotate()
        {
            if (_sw != null) { _sw.Dispose(); _sw = null; _fs = null; }
            if (_keep > 0)
            {
                string last = _path + "." + _keep;
                if (File.Exists(last)) File.Delete(last);
                for (int i = _keep - 1; i >= 1; i--)
                {
                    string src = _path + "." + i;
                    if (File.Exists(src)) File.Move(src, _path + "." + (i + 1));
                }
                if (File.Exists(_path)) File.Move(_path, _path + ".1");
            }
            else
            {
                if (File.Exists(_path)) File.Delete(_path);
            }
            Open();
        }
    }

    // ------------------------------------------- сборка командной строки java
    internal static class Cmd
    {
        // Экранирование аргумента по правилам разбора командной строки в Windows.
        public static string Quote(string a)
        {
            if (a == null) return "\"\"";
            if (a.Length == 0) return "\"\"";
            if (a.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return a;

            StringBuilder sb = new StringBuilder("\"");
            int bs = 0;
            for (int i = 0; i < a.Length; i++)
            {
                char ch = a[i];
                if (ch == '\\') { bs++; continue; }
                if (ch == '"')
                {
                    sb.Append('\\', bs * 2 + 1);
                    sb.Append('"');
                    bs = 0;
                    continue;
                }
                if (bs > 0) { sb.Append('\\', bs); bs = 0; }
                sb.Append(ch);
            }
            if (bs > 0) sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ служба
    public sealed class JarService : ServiceBase
    {
        private string _configPath;
        private Config _cfg;
        private RotatingLog _log;
        private Process _child;
        private volatile bool _stopping;
        private readonly ManualResetEvent _stopGate = new ManualResetEvent(false);

        public JarService(string configPath)
        {
            _configPath = configPath;
            CanStop = true;
            CanShutdown = true;
            CanPauseAndContinue = false;
            AutoLog = false;   // события пишем в свой лог, а не в EventLog
        }

        protected override void OnStart(string[] startArgs)
        {
            try
            {
                if (string.IsNullOrEmpty(_configPath))
                    _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ServiceName + ".conf");

                _cfg = Config.Load(_configPath);
                _log = new RotatingLog(_cfg.LogFile, _cfg.LogMaxBytes, _cfg.LogKeep);
                _log.Write("=== служба '" + ServiceName + "' запускается, конфиг: " + _configPath);

                _stopping = false;
                _stopGate.Reset();
                Thread t = new Thread(delegate() { Monitor(startArgs); });
                t.IsBackground = true;
                t.Name = "service4jar-monitor";
                t.Start();
            }
            catch (Exception ex)
            {
                try { if (_log != null) _log.Write("FATAL: " + ex); }
                catch
                {
                    try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ServiceName + ".err.log"), DateTime.Now + " " + ex + Environment.NewLine); }
                    catch { }
                }
                ExitCode = 1;
                try { Stop(); } catch { }
            }
        }

        protected override void OnStop()
        {
            _stopping = true;
            _stopGate.Set();

            Process p = _child;
            if (p == null || _cfg == null) return;

            try { RequestAdditionalTime(Math.Min(_cfg.StopTimeoutSec, 3600) * 1000); } catch { }

            _log.Write("остановка: приложение pid=" + p.Id);

            // 1) мягкая остановка через прикладной HTTP-endpoint, если он задан
            if (!string.IsNullOrEmpty(_cfg.ShutdownUrl))
            {
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(_cfg.ShutdownUrl);
                    req.Method = "GET";
                    req.Timeout = 3000;
                    req.ReadWriteTimeout = 3000;
                    using (WebResponse resp = req.GetResponse()) { }
                    _log.Write("отправлен запрос на остановку: " + _cfg.ShutdownUrl);
                }
                catch (Exception ex) { _log.Write("запрос на остановку не удался: " + ex.Message); }
            }

            // 2) ждём самостоятельного выхода
            try
            {
                if (p.WaitForExit(Math.Min(_cfg.StopTimeoutSec, 3600) * 1000))
                {
                    _log.Write("java завершился штатно, код " + p.ExitCode);
                    return;
                }
            }
            catch (Exception ex) { _log.Write("ожидание выхода не удалось: " + ex.Message); }

            // 3) аварийное завершение
            _log.Write("таймаут мягкой остановки - убиваем java pid=" + p.Id);
            try { p.Kill(); p.WaitForExit(5000); }
            catch (Exception ex) { _log.Write("kill не удался: " + ex.Message); }
            _log.Write("=== служба остановлена");
        }

        protected override void OnShutdown() { OnStop(); }

        // ------------------------------------------------------------------ цикл
        private void Monitor(string[] startArgs)
        {
            Queue<DateTime> restarts = new Queue<DateTime>();
            while (!_stopping)
            {
                Process p = null;
                try
                {
                    p = StartChild(startArgs);
                    p.WaitForExit();          // без таймаута: дождёмся и вычитаем весь stdout/stderr
                }
                catch (Exception ex)
                {
                    _log.Write("ошибка запуска/работы java: " + ex);
                }

                if (_stopping) break;

                if (p != null)
                {
                    try { _log.Write("java завершился, код " + p.ExitCode); } catch { }
                    try { p.Dispose(); } catch { }
                    p = null;
                    _child = null;
                }

                DateTime now = DateTime.UtcNow;
                restarts.Enqueue(now);
                while (restarts.Count > 0 && (now - restarts.Peek()).TotalMinutes > _cfg.RestartWindowMin)
                    restarts.Dequeue();

                if (restarts.Count > _cfg.RestartMaxInWindow)
                {
                    _log.Write(string.Format("превышен лимит перезапусков ({0} за {1} мин) - останавливаемся",
                                             _cfg.RestartMaxInWindow, _cfg.RestartWindowMin));
                    ExitCode = 1;
                    _stopping = true;
                    _log.Write("=== service failed");
                    try { Stop(); } catch { }
                    return;
                }

                int delay = Math.Min(Math.Max(_cfg.RestartDelaySec, 0), 3600);
                _log.Write(string.Format("перезапуск через {0} с", delay));
                if (_stopGate.WaitOne(delay * 1000)) break;
            }
            _log.Write("=== монитор завершён");
        }

        private Process StartChild(string[] startArgs)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = _cfg.Java;
            psi.Arguments = BuildCommandLine(startArgs);
            psi.WorkingDirectory = _cfg.WorkDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            for (int i = 0; i < _cfg.Env.Count; i++)
                psi.EnvironmentVariables[_cfg.Env[i].Key] = _cfg.Env[i].Value;

            _log.Write("запуск: " + _cfg.Java + " " + psi.Arguments);

            Process p = new Process();
            p.StartInfo = psi;
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data != null) _log.Write("[out] " + e.Data);
            };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data != null) _log.Write("[err] " + e.Data);
            };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            _child = p;
            if (_stopping) { try { p.Kill(); } catch { } }   // гонка со Stop() в момент запуска
            _log.Write("java запущен, pid=" + p.Id);
            return p;
        }

        private string BuildCommandLine(string[] startArgs)
        {
            StringBuilder sb = new StringBuilder();
            if (_cfg.JvmArgs.Length > 0) sb.Append(_cfg.JvmArgs).Append(' ');   // JVM-опции ДО -jar
            sb.Append("-jar ").Append(Cmd.Quote(_cfg.Jar));
            if (_cfg.AppArgs.Length > 0) sb.Append(' ').Append(_cfg.AppArgs);
            if (startArgs != null)
            {
                for (int i = 0; i < startArgs.Length; i++)
                    sb.Append(' ').Append(Cmd.Quote(startArgs[i]));
            }
            return sb.ToString();
        }

        // -------------------------------------------------- отладочный запуск
        internal static int RunForeground(Config cfg)
        {
            StringBuilder sb = new StringBuilder();
            if (cfg.JvmArgs.Length > 0) sb.Append(cfg.JvmArgs).Append(' ');
            sb.Append("-jar ").Append(Cmd.Quote(cfg.Jar));
            if (cfg.AppArgs.Length > 0) sb.Append(' ').Append(cfg.AppArgs);

            Console.WriteLine("workdir : " + cfg.WorkDir);
            Console.WriteLine("command : " + cfg.Java + " " + sb);

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = cfg.Java;
            psi.Arguments = sb.ToString();
            psi.WorkingDirectory = cfg.WorkDir;
            psi.UseShellExecute = false;
            for (int i = 0; i < cfg.Env.Count; i++)
                psi.EnvironmentVariables[cfg.Env[i].Key] = cfg.Env[i].Value;

            Process p = Process.Start(psi);
            Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                try { if (!p.HasExited) p.Kill(); } catch { }
            };
            p.WaitForExit();
            return p.ExitCode;
        }
    }

    // ------------------------------------------------------------------ entry
    internal static class Program
    {
        private static void Usage()
        {
            Console.WriteLine("service4jar.exe <config.conf> [--console]");
            Console.WriteLine("  <config.conf>  путь к конфигу; по умолчанию <каталог exe>\\<имя службы>.conf");
            Console.WriteLine("  --config FILE  то же явно");
            Console.WriteLine("  --console      запустить java в текущей консоли (отладка, без SCM)");
        }

        private static int Main(string[] args)
        {
            string configPath = null;
            bool console = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--config" || a == "-c")
                {
                    if (i + 1 < args.Length) configPath = args[++i];
                }
                else if (a == "--console") console = true;
                else if (a == "--help" || a == "/?" || a == "-h") { Usage(); return 0; }
                else if (configPath == null && a.Length > 0 && a[0] != '-') configPath = a;
            }

            if (console)
            {
                if (configPath == null) { Console.Error.WriteLine("для --console нужен путь к конфигу"); return 2; }
                try { return JarService.RunForeground(Config.Load(configPath)); }
                catch (Exception ex) { Console.Error.WriteLine("ошибка: " + ex); return 1; }
            }

            try
            {
                ServiceBase.Run(new JarService(configPath));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("не удалось стартовать как служба (процесс запущен не Service Control Manager?).");
                Console.Error.WriteLine("Для отладки: service4jar.exe <config.conf> --console");
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
    }
}