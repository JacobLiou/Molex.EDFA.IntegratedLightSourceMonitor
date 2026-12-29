using System.Globalization;
using System.IO;
using System.Text.Json;
using TopologyDesigner.Contract;
using TopologyDesigner.ViewModels;

namespace TopologyDesigner;

public partial class MainWindow
{
    public int RunBaselineSelfTest()
    {
        var failures = new List<string>();
        void Check(bool condition, string message)
        {
            if (!condition)
                failures.Add(message);
        }

        Check(_viewModel.Nodes.Count == 38, $"baseline: expected 38 nodes, got {_viewModel.Nodes.Count}");
        Check(_viewModel.Links.Count == 70, $"baseline: expected 70 links, got {_viewModel.Links.Count}");
        Check(_viewModel.RackNodes.Count == 3, $"baseline: expected 3 racks, got {_viewModel.RackNodes.Count}");
        Check(_viewModel.Nodes.Count(n => n.Kind == TopologyNodeKind.Splitter) == 6, "baseline: expected 6 splitters");
        Check(_viewModel.Nodes.Count(n => n.Kind == TopologyNodeKind.Station) == 24, "baseline: expected 24 stations");
        Check(_viewModel.UnplacedDevices.Count == 0, $"baseline: all enabled PD/WBA devices should be placed, got {_viewModel.UnplacedDevices.Count} pending");
        Check(!_viewModel.HasValidationErrors, $"baseline: validation errors: {_viewModel.ValidationSummary}");
        Check(_viewModel.ValidationIssues.Count == 1
            && _viewModel.ValidationIssues[0].Severity == DesignerIssueSeverity.Warning
            && _viewModel.ValidationIssues[0].Message.Contains("WM"),
            $"baseline: expected only the WM system identity warning, got {_viewModel.ValidationIssueSummary}");

        var sources = _viewModel.GetBatchSourceDevices();
        Check(sources.Count == 2, $"baseline: expected 2 channel-capable PD devices, got {sources.Count}");
        Check(sources.FirstOrDefault(n => n.DeviceSn == "S2")?.ChannelCount == 27, "baseline: S2 channel count must be 27");
        Check(sources.FirstOrDefault(n => n.DeviceSn == "S3")?.ChannelCount == 23, "baseline: S3 channel count must be 23");
        var expressionChannels = ChannelRangeParser.Parse("1-8,12,16-20", 50);
        Check(expressionChannels.IsValid && expressionChannels.Channels.Count == 14
            && ChannelRangeParser.Format(expressionChannels.Channels) == "1-8,12,16-20",
            "baseline: channel expression did not preserve the 14-channel selection");
        Check(ChannelRangeParser.Parse("1-27", 27).Channels.Count == 27
            && ChannelRangeParser.Parse("1-23", 23).Channels.Count == 23,
            "baseline: full S2/S3 channel expressions must select all channels without individual clicks");

        foreach (var (sn, count) in new[] { ("S2", 27), ("S3", 23) })
        {
            for (var channel = 0; channel < count; channel++)
            {
                var outgoing = _viewModel.Links.Count(l => l.FromChannelIndex == channel
                    && string.Equals(l.FromNode.DeviceSn, sn, StringComparison.OrdinalIgnoreCase));
                Check(outgoing == 1, $"baseline: {sn} CH{channel + 1} expected one outgoing link, got {outgoing}");
            }
        }

        foreach (var (splitterId, inputs, outputs) in new[]
        {
            ("split-c1", 9, 3), ("split-c2", 9, 3), ("split-c3", 9, 3),
            ("split-l1", 8, 4), ("split-l2", 8, 4), ("split-l3", 3, 3)
        })
        {
            var inputCount = _viewModel.Links.Count(l => l.ToNode.Id == splitterId && l.FromChannelIndex >= 0);
            var outputCount = _viewModel.Links.Count(l => l.FromNode.Id == splitterId && l.FromChannelIndex == -1);
            Check(inputCount == inputs, $"baseline: {splitterId} expected {inputs} inputs, got {inputCount}");
            Check(outputCount == outputs, $"baseline: {splitterId} expected {outputs} outputs, got {outputCount}");
        }

        for (var channel = 16; channel <= 19; channel++)
        {
            var expectedTarget = $"station-l{channel - 7:00}";
            Check(_viewModel.Links.Any(l => l.FromNode.DeviceSn == "S3"
                && l.FromChannelIndex == channel && l.ToNode.Id == expectedTarget),
                $"baseline: S3 CH{channel + 1} direct link to {expectedTarget} missing");
        }

        Check(_viewModel.Nodes.FirstOrDefault(n => n.Id == "dev-s2")?.ContainerId == "rack-c", "baseline: S2 must belong to rack-c");
        Check(_viewModel.Nodes.FirstOrDefault(n => n.Id == "dev-s3")?.ContainerId == "rack-l", "baseline: S3 must belong to rack-l");
        Check(_viewModel.Nodes.FirstOrDefault(n => n.Id == "rack-expansion")?.ContainedCount == 0, "baseline: expansion rack must remain empty");

        foreach (var link in _viewModel.Links)
        {
            var fromHit = DesignerLinkViewModel.AnchorsOf(link.FromNode)
                .Any(a => Math.Abs(a.X - link.X1) < 0.01 && Math.Abs(a.Y - link.Y1) < 0.01);
            var toHit = DesignerLinkViewModel.AnchorsOf(link.ToNode)
                .Any(a => Math.Abs(a.X - link.X2) < 0.01 && Math.Abs(a.Y - link.Y2) < 0.01);
            Check(fromHit && toHit, $"baseline: link '{link.ToolTipText}' endpoint is not on an anchor");
            var points = link.RoutePoints;
            for (var i = 1; i < points.Count; i++)
            {
                var dx = Math.Abs(points[i].X - points[i - 1].X);
                var dy = Math.Abs(points[i].Y - points[i - 1].Y);
                Check(dx <= 0.01 || dy <= 0.01, $"baseline: link '{link.ToolTipText}' has a diagonal segment");
                Check(dx > 0.01 || dy > 0.01, $"baseline: link '{link.ToolTipText}' has duplicate consecutive points");
            }
        }

        var s2Node = _viewModel.Nodes.FirstOrDefault(n => n.DeviceSn == "S2");
        var splitC1 = _viewModel.Nodes.FirstOrDefault(n => n.Id == "split-c1");
        var splitC2 = _viewModel.Nodes.FirstOrDefault(n => n.Id == "split-c2");
        if (s2Node is not null && splitC1 is not null && splitC2 is not null)
        {
            var duplicatePlan = _viewModel.PreviewBatchLinks(
                BatchLinkMode.ChannelsToSingleTarget, s2Node, Enumerable.Range(0, 9), new[] { splitC1 });
            Check(duplicatePlan.DuplicateCount == 9 && duplicatePlan.CreateCount == 0 && !duplicatePlan.CanApply,
                $"baseline: duplicate plan mismatch ({duplicatePlan.Summary})");
            var beforeDuplicateApply = _viewModel.Links.Count;
            var duplicateResult = _viewModel.ApplyBatchLinks(duplicatePlan);
            Check(duplicateResult.Created == 0 && _viewModel.Links.Count == beforeDuplicateApply,
                "baseline: duplicate apply changed the graph");

            var conflictPlan = _viewModel.PreviewBatchLinks(
                BatchLinkMode.ChannelsToSingleTarget, s2Node, new[] { 0 }, new[] { splitC2 });
            Check(conflictPlan.ConflictCount == 1 && !conflictPlan.CanApply,
                $"baseline: cross-target conflict was not detected ({conflictPlan.Summary})");
        }

        var beforeBatchCreateNodes = _viewModel.Nodes.Count;
        var beforeBatchCreateLinks = _viewModel.Links.Count;
        var beforeBatchCreateDepth = _viewModel.UndoDepth;
        var beforeBatchCreateContent = _viewModel.Nodes.ToList();
        var batchStations = _viewModel.BatchCreateNodes(
            TopologyNodeKind.Station, "工位 T", 1, 24, 0, BatchCreateLayout.Grid);
        var addedStations = _viewModel.Nodes.Skip(beforeBatchCreateNodes).ToList();
        Check(batchStations == 24 && addedStations.Count == 24,
            $"baseline: expected 24 batch stations, got {batchStations}");
        Check(_viewModel.Nodes.Count == beforeBatchCreateNodes + 24
            && _viewModel.Links.Count == beforeBatchCreateLinks
            && _viewModel.UndoDepth == beforeBatchCreateDepth + 1,
            "baseline: batch station creation must preserve links and add one undo step");
        Check(addedStations.FirstOrDefault()?.Label == "工位 T01"
            && addedStations.LastOrDefault()?.Label == "工位 T24",
            "baseline: batch station labels are incorrect");
        Check(addedStations.Take(5).Select(n => n.Y).Distinct().Count() == 1
            && addedStations.Take(5).Select(n => n.X).Distinct().Count() == 5,
            "baseline: 24 stations should form a five-column grid");
        foreach (var added in addedStations)
        {
            Check(!beforeBatchCreateContent.Any(existing => RectsOverlap(existing, added)),
                $"baseline: batch station '{added.Label}' overlaps existing content");
        }
        _viewModel.UndoCommand.Execute(null);
        Check(_viewModel.Nodes.Count == beforeBatchCreateNodes && _viewModel.Links.Count == beforeBatchCreateLinks,
            "baseline: one undo did not remove all 24 stations");
        _viewModel.RedoCommand.Execute(null);
        Check(_viewModel.Nodes.Count == beforeBatchCreateNodes + 24 && _viewModel.Links.Count == beforeBatchCreateLinks,
            "baseline: redo did not restore all 24 stations");
        _viewModel.UndoCommand.Execute(null);
        Check(_viewModel.Nodes.Count == beforeBatchCreateNodes && _viewModel.Links.Count == beforeBatchCreateLinks,
            "baseline: final undo did not restore the original benchmark");
        App.Log("BASELINE batch-create: 24 stations/five-column-grid/no-overlap/one-step-undo-redo verified");

        var waveplanFailureCount = failures.Count;
        try
        {
            var driverPath = Path.GetFullPath(_viewModel.DriverSourcePath
                ?? throw new FileNotFoundException("baseline device directory was not loaded"));
            var baselineDir = Path.GetDirectoryName(driverPath)!;
            var waveplanPath = Path.GetFullPath(Path.Combine(
                baselineDir, "..", "..", "..", "..", "legacy", "Multi Wave Station Verify old",
                "WindowsFormsApplication1", "config", "waveplan.csv"));
            var waveplanLines = File.ReadAllLines(waveplanPath);
            using var driverDoc = JsonDocument.Parse(File.ReadAllText(driverPath));
            var driverDevices = driverDoc.RootElement.GetProperty("Devices").EnumerateArray().ToList();
            foreach (var (sn, expectedCount) in new[] { ("S2", 27), ("S3", 23) })
            {
                var waveplanColumns = waveplanLines
                    .Select(line => line.Split(','))
                    .First(columns => string.Equals(columns[0], sn, StringComparison.OrdinalIgnoreCase));
                var expected = waveplanColumns.Skip(11).Take(expectedCount)
                    .Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToList();
                var channels = driverDevices
                    .First(d => string.Equals(d.GetProperty("DeviceSN").GetString(), sn, StringComparison.OrdinalIgnoreCase))
                    .GetProperty("Channels").EnumerateArray()
                    .OrderBy(c => c.GetProperty("ChannelIndex").GetInt32()).ToList();
                Check(expected.Count == expectedCount && channels.Count == expectedCount,
                    $"baseline: {sn} waveplan/channel count mismatch");
                for (var i = 0; i < Math.Min(expected.Count, channels.Count); i++)
                {
                    Check(channels[i].GetProperty("ChannelIndex").GetInt32() == i,
                        $"baseline: {sn} channel index mismatch at position {i}");
                    var actual = channels[i].GetProperty("SpecWavelength").GetDouble();
                    Check(Math.Abs(actual - expected[i]) < 0.000000001,
                        $"baseline: {sn} CH{i + 1} wavelength {actual} != waveplan {expected[i]}");
                }
            }
        }
        catch (Exception ex)
        {
            failures.Add($"baseline: waveplan verification exception: {ex.Message}");
        }
        if (failures.Count == waveplanFailureCount)
            App.Log("BASELINE waveplan: all 50 wavelengths matched the legacy CSV");

        var tempPath = Path.Combine(Path.GetTempPath(), $"designer-real-scale-{Guid.NewGuid():N}.json");
        try
        {
            TopologyJson.Save(tempPath, _viewModel.ExportSettings());
            var reloaded = TopologyJson.Load(tempPath);
            Check(reloaded.Version == 2 && reloaded.Nodes.Count == 38 && reloaded.Links.Count == 70,
                $"baseline: round-trip mismatch (v{reloaded.Version}, nodes={reloaded.Nodes.Count}, links={reloaded.Links.Count})");
        }
        catch (Exception ex)
        {
            failures.Add($"baseline: round-trip exception: {ex.Message}");
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }

        const int manualActions = 3 + 5 + 6 + 24 + 70;
        const int designer11Actions = 3 + 3 + 6 + 24 + 7 + 6;
        const int designer12Actions = 3 + 3 + 2 + 2 + 7 + 6;
        const int designerTemplatesActions = 4 + 7;
        App.Log($"BASELINE metrics: nodes=38 links=70 channels=50 racks=3 splitters=6 stations=24 manualActions={manualActions} designer1.1Actions={designer11Actions} designer1.2Actions={designer12Actions} designerTemplatesActions={designerTemplatesActions} reductionFrom1.2={(1 - designerTemplatesActions / (double)designer12Actions):P1} actionReduction={(1 - designerTemplatesActions / (double)manualActions):P1}");
        foreach (var failure in failures)
            App.Log($"BASELINE FAIL: {failure}");
        App.Log(failures.Count == 0 ? "BASELINE PASS" : $"BASELINE FAILED ({failures.Count} failures)");
        return failures.Count;
    }
}
