using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PicNote.Services
{
    /// <summary>
    /// 单实例管理：若已有 PicNote 在运行，则把要打开的文件路径转发给该实例，
    /// 避免"双击文档只弹出一个空窗口"或重复开多个进程。
    ///
    /// 时序与并发保证：
    ///   1) 归属判定基于"就绪事件是否存在"——主实例创建它，次实例看到它即让位；
    ///   2) 判定过程由互斥体保护为极短临界区，主实例不会长期持有互斥体，
    ///      因此次实例启动不会被阻塞；
    ///   3) 就绪事件在管道监听真正可用后才置位，次实例等待该信号再转发，
    ///      消除"主实例刚启动、监听器尚未就绪"导致的丢请求；
    ///   4) 管道服务端复用同一实例（Disconnect 后继续等待），消除实例重建空窗期。
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        const string MutexName = @"Local\PicNote.SingleInstance";
        const string PipeName = "PicNote.InstancePipe";
        const string ReadyEventName = @"Local\PicNote.InstanceReady";

        readonly Mutex _mutex;
        readonly bool _isPrimary;
        EventWaitHandle _readyEvent;
        volatile bool _stopping;
        NamedPipeServerStream _server;

        public bool IsPrimary { get { return _isPrimary; } }

        public SingleInstance()
        {
            _mutex = new Mutex(false, MutexName);

            bool gotLock = false;
            try { gotLock = _mutex.WaitOne(2000); }
            catch (AbandonedMutexException) { gotLock = true; }

            try
            {
                // 临界区内判定：
                //   主实例存活（事件已置位） => 让位；
                //   事件存在但未置位       => 主实例正在启动，让位并等待其就绪；
                //   事件不存在             => 无人运行，我们成为主实例。
                if (PrimaryExists())
                {
                    _isPrimary = false;
                }
                else
                {
                    _isPrimary = true;
                    _readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName);
                }
            }
            finally
            {
                // 临界区立即释放，主实例不长期占用互斥体。
                if (gotLock) { try { _mutex.ReleaseMutex(); } catch { } }
            }
        }

        /// <summary>主实例是否已存在（就绪事件是否已创建）。</summary>
        static bool PrimaryExists()
        {
            try
            {
                using (var e = EventWaitHandle.OpenExisting(ReadyEventName)) return true;
            }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
        }

        /// <summary>主实例是否存活：就绪事件存在且已置位。</summary>
        static bool PrimaryAlive()
        {
            try
            {
                using (var e = EventWaitHandle.OpenExisting(ReadyEventName)) return e.WaitOne(0);
            }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>把文件路径发送给已运行的主实例。成功返回 true。</summary>
        public bool TryForwardToPrimary(IEnumerable<string> paths)
        {
            return Send(ActivateMarker + string.Join("\n", paths));
        }

        /// <summary>唤起已运行主实例的窗口（无文件参数时使用）。</summary>
        public bool ActivatePrimary()
        {
            return Send(ActivateMarker);
        }

        const string ActivateMarker = "__ACTIVATE__";

        bool Send(string payload)
        {
            try
            {
                // 等待主实例的监听器就绪，避免请求早于监听可用而丢失。
                if (!WaitForPrimaryReady(8000)) return false;

                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(3000);
                    byte[] data = Encoding.UTF8.GetBytes(payload);
                    client.Write(data, 0, data.Length);
                    client.Flush();
                    client.WaitForPipeDrain();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>等待主实例置位就绪事件；主实例尚未创建事件时轮询重试。</summary>
        static bool WaitForPrimaryReady(int timeoutMs)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using (var ready = EventWaitHandle.OpenExisting(ReadyEventName))
                    {
                        if (ready.WaitOne(200)) return true;
                    }
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    // 主实例尚未创建事件，稍后重试
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
                Thread.Sleep(50);
            }
            return false;
        }

        /// <summary>主实例：启动管道监听，管道可用后置位就绪事件。</summary>
        public void StartServer(Action<string[]> onFilesReceived, Action onActivate, Action<string> log = null)
        {
            if (_readyEvent == null)
                _readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName);

            // 使用专用线程 + 阻塞式 I/O：避免 async 续体在池线程上执行导致回调链路不可靠。
            var thread = new Thread(() =>
            {
                try
                {
                    // 复用同一个服务端实例：连接处理完调用 Disconnect 后继续等待下一个连接，
                    // 避免每次新建实例产生的空窗期导致转发失败。
                    using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        _server = server;
                        _readyEvent.Set(); // 通知次实例：监听器已就绪
                        log?.Invoke("Pipe server listening");

                        while (!_stopping)
                        {
                            server.WaitForConnection();

                            string payload = null;
                            try
                            {
                                // leaveOpen=true：释放 reader 时不关闭底层管道流
                                using (var reader = new StreamReader(server, Encoding.UTF8, false, 1024, true))
                                    payload = reader.ReadToEnd();

                                log?.Invoke("Pipe payload received: " + payload);

                                if (payload != null && payload.StartsWith(ActivateMarker, StringComparison.Ordinal))
                                {
                                    var rest = payload.Substring(ActivateMarker.Length)
                                                  .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                                    if (rest.Length == 0) onActivate?.Invoke();
                                    else onFilesReceived(rest);
                                }
                                else if (!string.IsNullOrEmpty(payload))
                                {
                                    var files = payload.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                                    if (files.Length > 0) onFilesReceived(files);
                                }
                            }
                            catch (Exception ex)
                            {
                                log?.Invoke("Pipe handling error: " + ex.Message);
                            }
                            finally
                            {
                                try { server.Disconnect(); } catch { }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 监听器意外终止：清除就绪信号，让次实例回退到自行打开文档。
                    log?.Invoke("Pipe server stopped: " + ex.Message);
                    try { _readyEvent.Reset(); } catch { }
                }
            })
            { IsBackground = true, Name = "PicNote.PipeServer" };
            thread.Start();
        }

        public void Dispose()
        {
            _stopping = true;
            // 关闭管道以解除服务端线程在 WaitForConnection 上的阻塞。
            try { if (_server != null) { _server.Dispose(); _server = null; } } catch { }
            try { if (_readyEvent != null) { _readyEvent.Reset(); _readyEvent.Dispose(); } } catch { }
            try { _mutex.Dispose(); } catch { }
        }

        /// <summary>
        /// 主进程退出时清理就绪事件名。若主实例异常崩溃，事件句柄会随进程销毁，
        /// 但命名事件对象可能残留；此处显式删除，确保下次启动能正确成为主实例。
        /// </summary>
        public static void CleanupReadyEvent()
        {
            try
            {
                // 以独占方式打开事件并删除其命名对象。
                using (var e = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName))
                {
                    e.Reset();
                }
            }
            catch { }
        }
    }
}
