using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elino.Application.Validation;
using Elino.Desktop.Localization;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Domain.Interfaces;

namespace Elino.Desktop.ViewModels;

public sealed partial class RoutingViewModel(
    LocalizationManager loc,
    IRoutingRepository routingRepo) : ViewModelBase(loc)
{
    [ObservableProperty] private RoutingRule? _selectedRule;
    [ObservableProperty] private string _ruleName = "Custom Rule";
    [ObservableProperty] private RoutingAction _ruleAction = RoutingAction.Direct;
    [ObservableProperty] private string _domainsCsv = string.Empty;
    [ObservableProperty] private string _suffixesCsv = string.Empty;
    [ObservableProperty] private string _cidrsCsv = string.Empty;
    [ObservableProperty] private string _portsCsv = string.Empty;
    [ObservableProperty] private string _processesCsv = string.Empty;
    [ObservableProperty] private string _protocolsCsv = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _compatibilityNotice = "Process-based split tunneling automatically uses sing-box (recommended with TUN mode).";

    public ObservableCollection<RoutingRule> Rules { get; } = [];
    public ObservableCollection<string> ConflictMessages { get; } = [];
    public ObservableCollection<string> RunningProcesses { get; } = [];
    public IReadOnlyList<RoutingAction> Actions { get; } = Enum.GetValues<RoutingAction>();

    public async Task LoadAsync()
    {
        Rules.Clear();
        var loaded = await routingRepo.GetRulesAsync();
        if (loaded.Count == 0)
        {
            // Sensible default rule set (local/LAN bypass)
            loaded =
            [
                new RoutingRule
                {
                    Name = "Local & Private Networks Bypass",
                    Priority = 1,
                    Enabled = true,
                    Action = RoutingAction.Direct,
                    IpCidrs = ["127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"]
                }
            ];
            await routingRepo.SaveRulesAsync(loaded);
        }

        foreach (var r in loaded.OrderBy(x => x.Priority))
        {
            Rules.Add(r);
        }

        RefreshConflicts();
        RefreshRunningProcesses();
    }

    partial void OnSelectedRuleChanged(RoutingRule? value)
    {
        if (value is null) return;
        RuleName = value.Name;
        RuleAction = value.Action;
        DomainsCsv = string.Join(", ", value.Domains);
        SuffixesCsv = string.Join(", ", value.DomainSuffixes);
        CidrsCsv = string.Join(", ", value.IpCidrs);
        PortsCsv = string.Join(", ", value.Ports);
        ProcessesCsv = string.Join(", ", value.ProcessNames);
        ProtocolsCsv = string.Join(", ", value.Protocols);
    }

    [RelayCommand]
    private void RefreshRunningProcesses()
    {
        RunningProcesses.Clear();
        try
        {
            var names = Process.GetProcesses()
                .Select(p => { try { return p.ProcessName + ".exe"; } catch { return ""; } })
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n)
                .Take(120);
            foreach (var n in names) RunningProcesses.Add(n);
        }
        catch
        {
            // Ignore restricted process enumeration
        }
    }

    [RelayCommand]
    private void AppendProcessName(string? procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return;
        var current = SplitCsv(ProcessesCsv);
        if (!current.Contains(procName, StringComparer.OrdinalIgnoreCase))
        {
            current.Add(procName);
            ProcessesCsv = string.Join(", ", current);
        }
    }

    [RelayCommand]
    private async Task AddOrUpdateRuleAsync()
    {
        if (string.IsNullOrWhiteSpace(RuleName))
        {
            StatusMessage = "Rule name is required.";
            return;
        }

        var rule = SelectedRule ?? new RoutingRule { Priority = Rules.Count + 1 };
        rule.Name = RuleName.Trim();
        rule.Action = RuleAction;
        rule.Domains = SplitCsv(DomainsCsv);
        rule.DomainSuffixes = SplitCsv(SuffixesCsv);
        rule.IpCidrs = SplitCsv(CidrsCsv);
        rule.Ports = SplitCsv(PortsCsv);
        rule.ProcessNames = SplitCsv(ProcessesCsv);
        rule.Protocols = SplitCsv(ProtocolsCsv);

        if (rule.Domains.Count == 0 && rule.DomainSuffixes.Count == 0 && rule.IpCidrs.Count == 0 &&
            rule.Ports.Count == 0 && rule.ProcessNames.Count == 0 && rule.Protocols.Count == 0)
        {
            StatusMessage = "Specify at least one domain, suffix, CIDR, port, protocol, or process filter.";
            return;
        }

        if (SelectedRule is null)
        {
            Rules.Add(rule);
        }
        else
        {
            var idx = Rules.IndexOf(SelectedRule);
            if (idx >= 0)
            {
                Rules[idx] = rule;
            }
        }

        await PersistRulesAsync();
        SelectedRule = null;
        StatusMessage = $"Saved routing rule '{rule.Name}'.";
    }

    [RelayCommand]
    private void NewRule()
    {
        SelectedRule = null;
        RuleName = "New Routing Rule";
        RuleAction = RoutingAction.Direct;
        DomainsCsv = SuffixesCsv = CidrsCsv = PortsCsv = ProcessesCsv = ProtocolsCsv = string.Empty;
    }

    [RelayCommand]
    private async Task MoveUpAsync(RoutingRule? rule)
    {
        if (rule is null) return;
        var idx = Rules.IndexOf(rule);
        if (idx <= 0) return;
        Rules.Move(idx, idx - 1);
        await PersistRulesAsync();
    }

    [RelayCommand]
    private async Task MoveDownAsync(RoutingRule? rule)
    {
        if (rule is null) return;
        var idx = Rules.IndexOf(rule);
        if (idx < 0 || idx >= Rules.Count - 1) return;
        Rules.Move(idx, idx + 1);
        await PersistRulesAsync();
    }

    [RelayCommand]
    private async Task DeleteRuleAsync(RoutingRule? rule)
    {
        if (rule is null) return;
        Rules.Remove(rule);
        await PersistRulesAsync();
    }

    [RelayCommand]
    private async Task SaveAllAsync() => await PersistRulesAsync();

    public string ExportRulesJson() => JsonSerializer.Serialize(Rules.ToList(), new JsonSerializerOptions { WriteIndented = true });

    public async Task ImportRulesJsonAsync(string json)
    {
        var parsed = JsonSerializer.Deserialize<List<RoutingRule>>(json);
        if (parsed is null)
        {
            StatusMessage = "Invalid routing rules JSON.";
            return;
        }
        Rules.Clear();
        foreach (var r in parsed) Rules.Add(r);
        await PersistRulesAsync();
        StatusMessage = $"Imported {Rules.Count} routing rule(s).";
    }

    private async Task PersistRulesAsync()
    {
        for (var i = 0; i < Rules.Count; i++)
        {
            Rules[i].Priority = i + 1;
        }
        await routingRepo.SaveRulesAsync([.. Rules]);
        RefreshConflicts();
    }

    private void RefreshConflicts()
    {
        ConflictMessages.Clear();
        foreach (var c in ServerProfileValidator.DetectRoutingConflicts([.. Rules]))
        {
            ConflictMessages.Add(c);
        }
    }

    private static List<string> SplitCsv(string raw)
        => [.. raw.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
