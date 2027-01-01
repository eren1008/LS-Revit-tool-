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
    /// Official Entry Point for MEP AUTO BIM on Autodesk Revit (2020-2027) — v3.2.0:
    /// All systems live directly in the Top Ribbon Tab ("MEP AUTO BIM") as dedicated standalone workspaces:
    /// [Fire] [HVAC] [Fire Alarm] [Life Safety] | [Full Project] | [Arch Revit Create from CAD] | [Family Setup] [About & License]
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

                // Always-On Silent Windows Auto-Updater in background
                try { RevitSilentAutoUpdater.Start(application.ControlledApplication.VersionNumber); } catch { }

                // Auto-sync Floor Plans whenever a project opens or switches
                application.ControlledApplication.DocumentOpened += OnDocumentOpened;
                application.ViewActivated += OnViewActivated;

                try { application.CreateRibbonTab(TabName); } catch { }
                string dllPath = Assembly.GetExecutingAssembly().Location;

                // Panel 1: Dedicated MEP Systems (Each opens its own focused Arch + Auto Design + Views 2D/3D window!)
                RibbonPanel systemsPanel = application.CreateRibbonPanel(TabName, "MEP Systems");
                systemsPanel.AddItem(new PushButtonData(
                    "BTN_SYS_FIRE", "Fire\nFighting", dllPath, typeof(OpenFireModuleCommand).FullName)
                {
                    ToolTip = "Open Fire Fighting & Gas Suppression workspace (Arch, Sprinklers/FHC/Extinguishers, CO2/FM-200/Novec, Views 2D/3D)"
                });
                systemsPanel.AddItem(new PushButtonData(
                    "BTN_SYS_HVAC", "HVAC &\nSmoke", dllPath, typeof(OpenHvacModuleCommand).FullName)
                {
                    ToolTip = "Open HVAC & Smoke Extract workspace (Arch, Ducted Split / Central AHU / Wall Split / Smoke, Views 2D/3D)"
                });
                systemsPanel.AddItem(new PushButtonData(
                    "BTN_SYS_ALARM", "Fire\nAlarm", dllPath, typeof(OpenAlarmModuleCommand).FullName)
                {
                    ToolTip = "Open Fire Alarm, Emergency Lighting & EXIT workspace (Arch, Auto Design, Views 2D/3D)"
                });
                systemsPanel.AddItem(new PushButtonData(
                    "BTN_SYS_LIFESAFETY", "Life\nSafety", dllPath, typeof(OpenLifeSafetyModuleCommand).FullName)
                {
                    ToolTip = "Open Life Safety & Egress workspace (Arch, PathOfTravel, Exit Zones & Facades, Views 2D/3D)"
                });

                // Panel 2: Full Project Coordinated Suite
                RibbonPanel fullProjPanel = application.CreateRibbonPanel(TabName, "Full Project");
                fullProjPanel.AddItem(new PushButtonData(
                    "BTN_FULL_PROJECT", "Full Project\n(HVAC + Fire)", dllPath, typeof(OpenFullProjectCommand).FullName)
                {
                    ToolTip = "Open Full Project Coordinated Designer: Roof Chillers, CHW FCUs, AHUs, Vertical Risers, Split ODUs & Multi-Floor Fire"
                });

                // Panel 3: Arch Revit Create from CAD
                RibbonPanel cadArchPanel = application.CreateRibbonPanel(TabName, "Arch Revit Create from CAD");
                cadArchPanel.AddItem(new PushButtonData(
                    "BTN_ARCH_FROM_CAD", "Arch Revit\nCreate from CAD", dllPath, typeof(OpenArchFromCadCommand).FullName)
                {
                    ToolTip = "Import CAD floors (.dwg/.dxf) floor-by-floor with mm/m units, F.F.L. heights, 25cm concrete slabs & CAD-named Revit Rooms"
                });

                // Panel 4: Settings, Family Setup & About
                RibbonPanel settingsPanel = application.CreateRibbonPanel(TabName, "Settings & About");
                settingsPanel.AddItem(new PushButtonData(
                    "BTN_FAMILY_SETUP", "Family &\nTypes Setup", dllPath, typeof(OpenFamilyMapperCommand).FullName)
                {
                    ToolTip = "Configure Revit Families, Pipe/Duct Types, and Routing Preferences"
                });
                settingsPanel.AddItem(new PushButtonData(
                    "BTN_ABOUT_SETTINGS", "About &\nLicense", dllPath, typeof(OpenAboutModuleCommand).FullName)
                {
                    ToolTip = $"{LicenseConfig.PreparedByCredit} — Settings, License Activation & Auto-Update Status"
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
                MepProjectStateManager.SyncFloorPlansFromDocument(e.Document);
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
                    MepProjectStateManager.SyncFloorPlansFromDocument(doc);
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

    internal static class ModuleLaunchHelper
    {
        public static Result Launch(ExternalCommandData commandData, MepSystemModuleKind kind, ref string message)
        {
            try
            {
                RevitExternalEventDispatcher.Initialize();
                Document doc = commandData.Application.ActiveUIDocument?.Document;
                if (kind != MepSystemModuleKind.About && (doc == null || doc.IsFamilyDocument))
                {
                    TaskDialog.Show("MEP AUTO BIM", "Please open a Revit project first.");
                    return Result.Cancelled;
                }
                MepSystemModuleWindow.ShowOrActivate(kind, doc);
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
    public class OpenFireModuleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ModuleLaunchHelper.Launch(commandData, MepSystemModuleKind.Fire, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenHvacModuleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ModuleLaunchHelper.Launch(commandData, MepSystemModuleKind.Hvac, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenAlarmModuleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ModuleLaunchHelper.Launch(commandData, MepSystemModuleKind.FireAlarm, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenLifeSafetyModuleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ModuleLaunchHelper.Launch(commandData, MepSystemModuleKind.LifeSafety, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class OpenAboutModuleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ModuleLaunchHelper.Launch(commandData, MepSystemModuleKind.About, ref message);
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
                MepProjectStateManager.SyncFloorPlansFromDocument(doc);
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
}
