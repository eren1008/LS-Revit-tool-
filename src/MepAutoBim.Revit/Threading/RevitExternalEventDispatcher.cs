using System;
using System.Collections.Concurrent;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace MepAutoBim.Revit.Threading
{
    public class RevitQueuedTask
    {
        public string Title { get; set; }
        public bool WrapInTransaction { get; set; }
        public bool AllowNoDocument { get; set; }
        public Action<UIApplication, Document> ExecuteBody { get; set; }
        public Action<string> OnDone { get; set; }
        public Action<Exception> OnError { get; set; }
    }

    public sealed class RevitExternalEventDispatcher : IExternalEventHandler
    {
        private readonly ConcurrentQueue<RevitQueuedTask> _queue = new ConcurrentQueue<RevitQueuedTask>();
        private ExternalEvent _extEvent;

        public static RevitExternalEventDispatcher Instance { get; private set; }

        private RevitExternalEventDispatcher() { }

        public static void Initialize()
        {
            if (Instance != null) return;
            var inst = new RevitExternalEventDispatcher();
            inst._extEvent = ExternalEvent.Create(inst);
            Instance = inst;
        }

        public static void Enqueue(
            string title,
            Action<UIApplication, Document> executeBody,
            bool wrapInTransaction = false,
            Action<string> onDone = null,
            Action<Exception> onError = null,
            bool allowNoDocument = false)
        {
            if (Instance == null || Instance._extEvent == null)
            {
                onError?.Invoke(new InvalidOperationException("ExternalEventDispatcher is not initialized yet."));
                return;
            }

            Instance._queue.Enqueue(new RevitQueuedTask
            {
                Title = title ?? "MEP Auto Task",
                WrapInTransaction = wrapInTransaction,
                AllowNoDocument = allowNoDocument,
                ExecuteBody = executeBody,
                OnDone = onDone,
                OnError = onError
            });

            Instance._extEvent.Raise();
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out RevitQueuedTask task))
            {
                try
                {
                    UIDocument uidoc = app?.ActiveUIDocument;
                    Document doc = uidoc?.Document;
                    if (doc == null && !task.AllowNoDocument)
                    {
                        task.OnDone?.Invoke("⚠️ Please open a Revit project first.");
                        continue;
                    }

                    if (task.WrapInTransaction)
                    {
                        if (doc.IsReadOnly)
                        {
                            task.OnDone?.Invoke("⚠️ The active Revit document is read-only.");
                            continue;
                        }
                        using (var tx = new Transaction(doc, $"MEP AUTO BIM — {task.Title}"))
                        {
                            tx.Start();
                            task.ExecuteBody?.Invoke(app, doc);
                            tx.Commit();
                        }
                    }
                    else
                    {
                        task.ExecuteBody?.Invoke(app, doc);
                    }

                    if (task.OnDone != null)
                        task.OnDone($"✅ {task.Title}");
                }
                catch (Exception ex)
                {
                    task.OnError?.Invoke(ex);
                }
            }
        }

        public string GetName() => "MEP AUTO BIM ExternalEvent Dispatcher";
    }
}
