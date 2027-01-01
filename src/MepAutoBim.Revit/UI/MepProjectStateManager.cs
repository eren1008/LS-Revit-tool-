using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using MepAutoBim.Core.Models;
using MepAutoBim.Revit.Collectors;
using MepAutoBim.Revit.Threading;

namespace MepAutoBim.Revit.UI
{
    /// <summary>
    /// Shared project state hub for all Top-Ribbon standalone module windows
    /// (Fire, HVAC, Fire Alarm, Life Safety, Full Project, Arch from CAD, About).
    /// </summary>
    public static class MepProjectStateManager
    {
        public static ObservableCollection<MepFloorPlanItem> Floors { get; } = new ObservableCollection<MepFloorPlanItem>();
        public static ObservableCollection<MepRoomModel> Rooms { get; } = new ObservableCollection<MepRoomModel>();
        public static ArchScanResult LatestScan { get; private set; }

        public static event Action<ArchScanResult> StateUpdated;
        public static event Action<string> StatusBroadcast;

        private static void RunOnUi(Action action)
        {
            if (action == null) return;
            var disp = Application.Current != null ? Application.Current.Dispatcher : null;
            if (disp != null && !disp.CheckAccess())
                disp.Invoke(action);
            else
                action();
        }

        public static void BroadcastStatus(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            RunOnUi(() => StatusBroadcast?.Invoke(message));
        }

        public static void SyncFloorPlansFromDocument(Document doc)
        {
            if (doc == null || doc.IsFamilyDocument) return;
            var collected = RevitArchScanner.CollectProjectFloorPlans(doc);

            var prevSelected = new HashSet<long>(Floors.Where(f0 => f0.IsSelected).Select(f0 => f0.LevelElementId));
            if (prevSelected.Count > 0)
            {
                foreach (var fp in collected)
                    fp.IsSelected = prevSelected.Contains(fp.LevelElementId);
            }

            var selectedNow = collected.Where(f0 => f0.IsSelected).ToList();
            ArchScanResult scan = selectedNow.Count > 0
                ? RevitArchScanner.ScanSelectedLevels(doc, selectedNow)
                : null;

            RunOnUi(() =>
            {
                Floors.Clear();
                foreach (var fp in collected) Floors.Add(fp);
                ApplyScanResult(scan);
                StatusBroadcast?.Invoke($"Loaded {collected.Count} Floor Plan(s) and auto-scanned selected floors.");
            });
        }

        public static void TriggerAutoScanForCheckedFloors()
        {
            var checkedFloors = Floors.Where(f0 => f0.IsSelected).ToList();
            if (checkedFloors.Count == 0)
            {
                RunOnUi(() =>
                {
                    Rooms.Clear();
                    LatestScan = null;
                    StateUpdated?.Invoke(null);
                    StatusBroadcast?.Invoke("Check at least one floor in the Arch tab to run auto-scan.");
                });
                return;
            }

            BroadcastStatus($"Auto-scanning architectural model for {checkedFloors.Count} floor(s)...");
            RevitExternalEventDispatcher.Enqueue(
                $"Auto-Scan {checkedFloors.Count} Floor(s)",
                (app, doc) =>
                {
                    var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                    RunOnUi(() =>
                    {
                        ApplyScanResult(scan);
                        StatusBroadcast?.Invoke($"✅ Auto-Scan Complete: {scan.Rooms.Count} Rooms | {scan.CorridorCount} Corridors | {scan.Stairs.Count} Stairs.");
                    });
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => BroadcastStatus("❌ Auto-Scan Error: " + ex.Message));
        }

        public static void RunAutoCreateSpacesForCheckedFloors()
        {
            var checkedFloors = Floors.Where(f0 => f0.IsSelected).ToList();
            if (checkedFloors.Count == 0)
            {
                BroadcastStatus("⚠️ Please check at least one floor first.");
                return;
            }

            BroadcastStatus("Creating MEP Spaces from enclosed architectural walls...");
            RevitExternalEventDispatcher.Enqueue(
                "Auto Create Spaces from Closed Walls",
                (app, doc) =>
                {
                    int created = RevitArchScanner.AutoCreateSpacesForLevels(doc, checkedFloors);
                    var scan = RevitArchScanner.ScanSelectedLevels(doc, checkedFloors);
                    RunOnUi(() =>
                    {
                        ApplyScanResult(scan);
                        StatusBroadcast?.Invoke($"✅ Created {created} new Space(s) and re-scanned automatically ({scan.Rooms.Count} rooms).");
                    });
                },
                wrapInTransaction: false,
                onDone: null,
                onError: ex => BroadcastStatus("❌ " + ex.Message));
        }

        private static void ApplyScanResult(ArchScanResult scan)
        {
            LatestScan = scan;
            Rooms.Clear();
            if (scan != null)
            {
                foreach (var rm in scan.Rooms)
                    Rooms.Add(rm);
            }
            StateUpdated?.Invoke(scan);
            FullProjectWorkspaceWindow.NotifyFloorsUpdated();
        }
    }
}
