using System;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using MepAutoBim.Core.Licensing;
using MepAutoBim.Revit.Licensing;
using MepAutoBim.Revit.Threading;
using MepAutoBim.Revit.UI;

namespace MepAutoBim.Revit
{
    /// <summary>
    /// نقطة الدخول الرسمية لإضافة MEP AUTO BIM على Revit 2020-2027:
    /// تسجّل اللوحة الجانبية وتتابع فتح المشاريع وتغيير المساقط لسحب Floor Plans وفحصها تلقائياً بدون أي زر!
    /// </summary>
    public class RevitPluginApp : IExternalApplication
    {
        public const string TabName = "MEP AUTO BIM";
        private string _lastSyncedDocKey = "";

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                RevitExternalEventDispatcher.Initialize();

                // تشغيل التحديث الصامت التلقائي بالخلفية بدون أي نوافذ أو Setup
                try { RevitSilentAutoUpdater.Start(application.ControlledApplication.VersionNumber); } catch { }

                try
                {
                    application.RegisterDockablePane(
                        MepSidePanelProvider.PaneId,
                        "MEP Side Panel — Auto BIM",
                        new MepSidePanelProvider());
                }
                catch { }

                // ربط أحداث فتح المشروع وتفعيل المسقط لسحب Floor Plans تلقائياً بدون أي ضغطة زر
                application.ControlledApplication.DocumentOpened += OnDocumentOpened;
                application.ViewActivated += OnViewActivated;

                try { application.CreateRibbonTab(TabName); } catch { }
                string dllPath = Assembly.GetExecutingAssembly().Location;

                // Panel 1: Main MEP Side Panel & Family Mapper
                RibbonPanel mainPanel = application.CreateRibbonPanel(TabName, "MEP AUTO BIM");
                mainPanel.AddItem(new PushButtonData(
                    "BTN_MEP_SIDE_PANEL", "MEP Side\nPanel", dllPath, typeof(ToggleMepSidePanelCommand).FullName)
                {
                    ToolTip = "Show or hide the MEP Side Panel (Fire, Other Sys, HVAC, Alarm, Life Safety)"
                });
                mainPanel.AddItem(new PushButtonData(
                    "BTN_FAMILY_SETUP", "Family &\nTypes Setup", dllPath, typeof(OpenFamilyMapperCommand).FullName)
                {
                    ToolTip = "Configure Revit Families, Pipe/Duct Types, and Routing Preferences"
                });

                // Panel 2: Dedicated Top-Ribbon "Full Project" (HVAC Chiller/AHU/CHW-FCU/Ducted/Wall-Split + Full Building Fire!)
                RibbonPanel fullProjPanel = application.CreateRibbonPanel(TabName, "Full Project");
                fullProjPanel.AddItem(new PushButtonData(
                    "BTN_FULL_PROJECT", "Full Project\n(HVAC + Fire)", dllPath, typeof(OpenFullProjectCommand).FullName)
                {
                    ToolTip = "Open the Full Project Coordinated Designer: Roof Chillers, CHW FCUs, AHUs, Vertical Risers, Split ODUs & Multi-Floor Fire"
                });

                // Panel 3: Dedicated Top-Ribbon "Arch Revit Create from CAD" right next to Full Project!
                RibbonPanel cadArchPanel = application.CreateRibbonPanel(TabName, "Arch Revit Create from CAD");
                cadArchPanel.AddItem(new PushButtonData(
                    "BTN_ARCH_FROM_CAD", "Arch Revit\nCreate from CAD", dllPath, typeof(OpenArchFromCadCommand).FullName)
                {
                    ToolTip = "Import CAD floors (.dwg/.dxf) floor-by-floor with mm/m units, F.F.L. heights, 25cm concrete slabs & CAD-named Revit Rooms"
                });

                // Panel 4: Settings & License
                RibbonPanel infoPanel = application.CreateRibbonPanel(TabName, "License & Info");
                infoPanel.AddItem(new PushButtonData(
                    "BTN_UPDATE_LICENSE", "Update &\nLicense", dllPath, typeof(UpdateAndLicenseCommand).FullName)
                {
                    ToolTip = "Check cloud updates and manage plugin license activation"
                });
                infoPanel.AddItem(new PushButtonData(
                    "BTN_ABOUT_MEP", "About", dllPath, typeof(AboutMepAutoBimCommand).FullName)
                {
                    ToolTip = LicenseConfig.PreparedByCredit
                });

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("MEP AUTO BIM — Startup Error", ex.ToString());
                return Result.Failed;
            }
        }

        private void OnDocumentOpened(object sender, DocumentOpenedEventArgs e)
        {
            try
            {
                if (e?.Document == null || e.Document.IsFamilyDocument) return;
                _lastSyncedDocKey = e.Document.Title ?? "";
                MepSidePanelProvider.PanelInstance?.SyncFloorPlansFromDocument(e.Document);
            }
            catch { }
        }

        private void OnViewActivated(object sender, ViewActivatedEventArgs e)
        {
            try
            {
                Document doc = e?.Document;
                if (doc == null || doc.IsFamilyDocument) return;
                string key = doc.Title ?? "";
                if (!string.Equals(key, _lastSyncedDocKey, StringComparison.OrdinalIgnoreCase))
                {
                    _lastSyncedDocKey = key;
                    MepSidePanelProvider.PanelInstance?.SyncFloorPlansFromDocument(doc);
                }
            }
            catch { }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                RevitSilentAutoUpdater.Stop();
                application.ControlledApplication.DocumentOpened -= OnDocumentOpened;
                application.ViewActivated -= OnViewActivated;
            }
            catch { }
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class ToggleMepSidePanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitExternalEventDispatcher.Initialize();
                DockablePane pane = commandData.Application.GetDockablePane(MepSidePanelProvider.PaneId);
                if (pane != null)
                {
                    if (pane.IsShown()) pane.Hide();
                    else
                    {
                        pane.Show();
                        Document doc = commandData.Application.ActiveUIDocument?.Document;
                        if (doc != null && !doc.IsFamilyDocument)
                            MepSidePanelProvider.PanelInstance?.SyncFloorPlansFromDocument(doc);
                    }
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenFullProjectCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitExternalEventDispatcher.Initialize();
                Document doc = commandData.Application.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument)
                {
                    TaskDialog.Show("MEP AUTO BIM", "Please open a Revit project first to launch Full Project Designer.");
                    return Result.Cancelled;
                }
                if (MepSidePanelProvider.PanelInstance != null)
                    MepSidePanelProvider.PanelInstance.SyncFloorPlansFromDocument(doc);
                FullProjectWorkspaceWindow.ShowOrActivate();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenArchFromCadCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitExternalEventDispatcher.Initialize();
                Document doc = commandData.Application.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument)
                {
                    TaskDialog.Show("MEP AUTO BIM", "Please open a Revit project first to create Architecture from CAD.");
                    return Result.Cancelled;
                }
                ArchFromCadWindow.ShowOrActivate();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenFamilyMapperCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument?.Document;
            if (doc == null)
            {
                TaskDialog.Show("MEP AUTO BIM", "Please open a Revit project first to configure families.");
                return Result.Cancelled;
            }
            new FamilyMapperDialog(doc).ShowDialog();
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class UpdateAndLicenseCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitLicenseGuard.EnsureAuthorized(forceOpenDialog: true);
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class AboutMepAutoBimCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            TaskDialog.Show(
                "About — MEP AUTO BIM",
                $"{LicenseConfig.PreparedByCredit}\n{LicenseConfig.DeveloperTitle}\n\nEmail: {LicenseConfig.OwnerEmail}\nVersion: v{LicenseConfig.CurrentVersion}");
            return Result.Succeeded;
        }
    }
}
