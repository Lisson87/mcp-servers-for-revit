using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.Annotation
{
    public class CreateTextNoteCommand : ExternalEventCommandBase
    {
        private CreateTextNoteEventHandler _handler => (CreateTextNoteEventHandler)base.Handler;

        public override string CommandName => "create_text_note";

        public CreateTextNoteCommand(UIApplication uiApp)
            : base(new CreateTextNoteEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(parameters["textNotes"] as JArray);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("create_text_note timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create text notes: {ex.Message}", ex);
            }
        }
    }

    public class CreateTextNoteEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private JArray _textNotes;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JArray textNotes)
        {
            _textNotes = textNotes;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "create_text_note";

        public void Execute(UIApplication app)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                Result = Run(app, stopwatch);
            }
            catch (Exception ex)
            {
                Result = new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", ex.Message },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }
            finally
            {
                TaskCompleted = true;
                _resetEvent.Set();
            }
        }

        private object Run(UIApplication app, Stopwatch stopwatch)
        {
            Document doc = app.ActiveUIDocument?.Document;
            if (doc == null)
            {
                throw new InvalidOperationException("No active Revit document");
            }

            if (_textNotes == null || _textNotes.Count == 0)
            {
                throw new InvalidOperationException("textNotes must contain at least one item");
            }

            ElementId defaultTypeId = new FilteredElementCollector(doc)
                .OfClass(typeof(TextNoteType))
                .FirstElementId();

            if (defaultTypeId == null || defaultTypeId == ElementId.InvalidElementId)
            {
                throw new InvalidOperationException("No text note type found");
            }

            var results = new List<Dictionary<string, object>>();
            int created = 0;
            int skippedNotes = 0;

            // Client-side idempotency: skip notes already created with the same ref
            var textNoteRefIndex = ElementRef.Load(new FilteredElementCollector(doc).OfClass(typeof(TextNote)).WhereElementIsNotElementType());

            using (Transaction transaction = new Transaction(doc, "Create text notes"))
            {
                transaction.Start();
                try
                {
                    foreach (JToken token in _textNotes)
                    {
                        string itemRef = token.Value<string>("ref");
                        if (!string.IsNullOrWhiteSpace(itemRef) && textNoteRefIndex.TryGetValue(itemRef.Trim(), out long existingNoteId))
                        {
                            skippedNotes++;
                            results.Add(new Dictionary<string, object> { { "text", token.Value<string>("text") ?? "" }, { "success", true }, { "skipped", true }, { "textNoteId", existingNoteId } });
                            continue;
                        }

                        string text = token.Value<string>("text");
                        var itemResult = new Dictionary<string, object>
                        {
                            { "text", text ?? "" },
                            { "success", false },
                        };

                        try
                        {
                            if (string.IsNullOrWhiteSpace(text))
                            {
                                throw new InvalidOperationException("text is required");
                            }

                            int? viewId = token.Value<int?>("viewId");
                            View view = viewId.HasValue && viewId.Value > 0
                                ? doc.GetElement(ElementIdExtensions.FromValue(viewId.Value)) as View
                                : doc.ActiveView;

                            if (view == null)
                            {
                                throw new InvalidOperationException("View not found");
                            }

                            JToken position = token["position"];
                            if (position == null)
                            {
                                throw new InvalidOperationException("position is required");
                            }

                            var point = new XYZ(
                                (position.Value<double?>("x") ?? 0) / 304.8,
                                (position.Value<double?>("y") ?? 0) / 304.8,
                                (position.Value<double?>("z") ?? 0) / 304.8);

                            int? typeId = token.Value<int?>("textNoteTypeId");
                            ElementId noteTypeId = typeId.HasValue && typeId.Value > 0
                                ? ElementIdExtensions.FromValue(typeId.Value)
                                : defaultTypeId;

                            var options = new TextNoteOptions
                            {
                                TypeId = noteTypeId,
                                HorizontalAlignment = ParseAlignment(token.Value<string>("horizontalAlignment")),
                            };

                            TextNote note = TextNote.Create(doc, view.Id, point, text, options);
                            if (!string.IsNullOrWhiteSpace(itemRef))
                            {
                                try { ElementRef.Set(note, "mcp:" + itemRef.Trim()); } catch { /* ignore */ }
                            }
                            double width = token.Value<double?>("width") ?? 0;
                            if (width > 0)
                            {
                                note.Width = width / 304.8;
                            }

                            itemResult["success"] = true;
                            itemResult["textNoteId"] = note.Id.GetValue();
                            itemResult["viewId"] = view.Id.GetValue();
                            itemResult["viewName"] = view.Name;
                            created++;
                        }
                        catch (Exception ex)
                        {
                            itemResult["error"] = ex.Message;
                        }

                        results.Add(itemResult);
                    }

                    transaction.Commit();
                }
                catch
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                    {
                        transaction.RollBack();
                    }
                    throw;
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", created > 0 },
                { "created", created },
                { "skipped", skippedNotes },
                { "failed", results.Count - created },
                { "results", results },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private static HorizontalTextAlignment ParseAlignment(string alignment)
        {
            switch ((alignment ?? "").Trim().ToLowerInvariant())
            {
                case "center":
                    return HorizontalTextAlignment.Center;
                case "right":
                    return HorizontalTextAlignment.Right;
                default:
                    return HorizontalTextAlignment.Left;
            }
        }
    }
}
