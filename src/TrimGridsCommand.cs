using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevitGridScopeTrim
{
    [Transaction(TransactionMode.Manual)]
    public sealed class TrimGridsCommand : IExternalCommand
    {
        internal const string Title = "Выровнять оси по области видимости";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication application = commandData.Application;
            UIDocument uiDocument = application.ActiveUIDocument;
            Document document = uiDocument?.Document;
            if (document == null || document.IsFamilyDocument || document.IsReadOnly
                || !(document.ActiveView is ViewPlan view) || view.IsTemplate)
            {
                TaskDialog.Show(Title, "Откройте план в проекте Revit, доступном для редактирования.");
                return Result.Cancelled;
            }

            try
            {
                TaskDialogResult sourceAction = ShowSourceMenu();
                if (sourceAction == TaskDialogResult.Cancel)
                    return Result.Cancelled;

                ICollection<ElementId> selected = uiDocument.Selection.GetElementIds();
                var (scopeBox, placement, sourceLabel) = PickScope(application, uiDocument, view, selected, sourceAction);
                if (scopeBox == null)
                    return Result.Cancelled;

                ScopeFootprint footprint = GridTrimmer.ReadFootprint(scopeBox, placement);
                var preselectedGrids = selected.Select(document.GetElement).Where(IsGrid).Select(grid => new Reference(grid)).ToList();
                var grids = uiDocument.Selection.PickObjects(ObjectType.Element, new GridFilter(),
                        "Выберите оси текущего проекта и нажмите «Готово».", preselectedGrids)
                    .Select(reference => reference.ElementId).Distinct().Select(document.GetElement).ToList();

                if (grids.Count == 0)
                    return Result.Cancelled;

                GridTrimResult result = GridTrimmer.Trim(document, view, footprint, grids);
                ShowResult(scopeBox, sourceLabel, view, result);
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception exception)
            {
                message = $"Не удалось выровнять оси. {exception.Message}";
                return Result.Failed;
            }
        }

        private static TaskDialogResult ShowSourceMenu()
        {
            var dialog = new TaskDialog(Title)
            {
                MainInstruction = "Выберите источник области видимости",
                CommonButtons = TaskDialogCommonButtons.Cancel
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Выбрать связь на плане");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Выбрать связь из списка");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Текущий проект");
            return dialog.Show();
        }

        private static (Element Scope, Transform Placement, string SourceLabel) PickScope(UIApplication application,
            UIDocument uiDocument, ViewPlan view, ICollection<ElementId> selected, TaskDialogResult sourceAction)
        {
            Document host = uiDocument.Document;
            var owner = new RevitWindow(application.MainWindowHandle);
            List<(RevitLinkInstance Value, string Label)> sources = null;

            for (; sourceAction != TaskDialogResult.Cancel; sourceAction = ShowSourceMenu())
            {
                RevitLinkInstance link = null;
                switch (sourceAction)
                {
                    case TaskDialogResult.CommandLink1:
                        Reference picked = uiDocument.Selection.PickObject(ObjectType.Element, new LinkFilter(),
                            "Выберите экземпляр RVT-связи на плане.");
                        link = host.GetElement(picked.ElementId) as RevitLinkInstance;
                        if (link == null)
                            continue;
                        break;
                    case TaskDialogResult.CommandLink2:
                        sources = sources ?? GetSources(host);
                        link = PickLinkFromList(owner, sources, selected);
                        if (link == null)
                            continue;
                        break;
                    case TaskDialogResult.CommandLink3:
                        break;
                    default:
                        return default;
                }

                Document source = link == null ? host : link.GetLinkDocument();
                if (source == null)
                {
                    TaskDialog.Show(Title, "Выбранная связь недоступна. Выберите другой источник.");
                    continue;
                }

                string sourceLabel = link == null ? "Текущий проект" : GetLinkLabel(link);
                var scopes = GetScopes(source);
                if (scopes.Count == 0)
                {
                    TaskDialog.Show(Title, $"В источнике «{sourceLabel}» нет областей видимости. Выберите другой источник.");
                    continue;
                }

                int scopeIndex = scopes.Count == 1 ? 0 : -1;
                if (link == null)
                {
                    var hostScopes = scopes.Where(scope => selected.Contains(scope.Value.Id)).Take(2).ToList();
                    ElementId preferredHostScope = hostScopes.Count == 1 ? hostScopes[0].Value.Id
                        : view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)?.AsElementId();
                    int preferredIndex = scopes.FindIndex(scope => scope.Value.Id.Equals(preferredHostScope));
                    if (preferredIndex >= 0)
                        scopeIndex = preferredIndex;
                }

                using (var scopeDialog = new ChoiceDialog<Element>(
                    "Выберите область видимости", scopes, scopeIndex, canGoBack: true))
                {
                    DialogResult action = scopeDialog.ShowDialog(owner);
                    if (action == DialogResult.Retry)
                        continue;
                    if (action != DialogResult.OK)
                        return default;

                    Transform placement = link == null ? Transform.Identity : link.GetTotalTransform();
                    return (scopeDialog.SelectedValue, placement, sourceLabel);
                }
            }

            return default;
        }

        private static RevitLinkInstance PickLinkFromList(RevitWindow owner, List<(RevitLinkInstance Value, string Label)> sources,
            ICollection<ElementId> selected)
        {
            if (sources.Count == 0)
            {
                TaskDialog.Show(Title, "В текущем проекте нет загруженных RVT-связей.");
                return null;
            }

            int initialIndex = sources.Count == 1 ? 0 : sources.FindIndex(source => selected.Contains(source.Value.Id));
            using (var dialog = new ChoiceDialog<RevitLinkInstance>("Выберите экземпляр RVT-связи", sources, initialIndex))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedValue : null;
            }
        }

        private static List<(RevitLinkInstance Value, string Label)> GetSources(Document host)
        {
            using (var collector = new FilteredElementCollector(host))
            {
                var loadedTypes = new Dictionary<ElementId, bool>();
                var sources = new List<(RevitLinkInstance Value, string Label)>();
                var links = collector.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                    .OrderBy(link => link.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(link => link.Id.IntegerValue);

                foreach (RevitLinkInstance link in links)
                {
                    ElementId typeId = link.GetTypeId();
                    if (!loadedTypes.TryGetValue(typeId, out bool available))
                    {
                        available = host.GetElement(typeId) is RevitLinkType type && !type.IsNestedLink
                            && RevitLinkType.IsLoaded(host, typeId);
                        loadedTypes.Add(typeId, available);
                    }

                    if (available)
                        sources.Add((link, GetLinkLabel(link)));
                }

                return sources;
            }
        }

        private static string GetLinkLabel(RevitLinkInstance link) => $"{link.Name}  [ID {link.Id.IntegerValue}]";

        private static List<(Element Value, string Label)> GetScopes(Document source)
        {
            using (var collector = new FilteredElementCollector(source))
            {
                return collector.OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType()
                    .OrderBy(scope => scope.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(scope => scope.Id.IntegerValue)
                    .Select(scope => (scope, $"{scope.Name}  [ID {scope.Id.IntegerValue}]")).ToList();
            }
        }

        private static void ShowResult(Element scopeBox, string sourceLabel, ViewPlan view, GridTrimResult result)
        {
            var dialog = new TaskDialog(Title)
            {
                MainInstruction = $"Выровнено осей — {result.Updated}",
                MainContent = $"План «{view.Name}», область «{scopeBox.Name}».\nИсточник — {sourceLabel}.\n"
                    + $"Уже по границе — {result.AlreadyAligned}. Вновь закреплено — {result.NewlyPinned}. "
                    + $"Пропущено — {result.Skipped.Count}.",
                ExpandedContent = string.Join(Environment.NewLine, result.Skipped)
            };
            dialog.Show();
        }

        private static bool IsGrid(Element element) => element is Grid || element is MultiSegmentGrid;

        private sealed class GridFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) => IsGrid(element);

            public bool AllowReference(Reference reference, XYZ position) => false;
        }

        private sealed class LinkFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) => element is RevitLinkInstance;

            public bool AllowReference(Reference reference, XYZ position) => false;
        }

        private sealed class RevitWindow : IWin32Window
        {
            public RevitWindow(IntPtr handle)
            {
                Handle = handle;
            }

            public IntPtr Handle { get; }
        }
    }
}
