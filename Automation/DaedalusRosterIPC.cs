using System;
using Dalamud.Plugin.Ipc;

namespace Minerva.Automation;

/// <summary>
/// Fills <see cref="PartyRolesConfig"/> from Daedalus's LAN roster, so role-based mechanics resolve without anyone
/// assigning roles by hand. The roster arrives ordered by BossMod's own rules. The gate throws when Daedalus is
/// absent, so presence is probed on a timer.
/// </summary>
public sealed class DaedalusRosterIPC
{
    /// <summary>Daedalus heartbeats the roster about every 2s, so re-reading faster only burns JSON.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly ICallGateSubscriber<string> getRosterJson;
    private DateTime lastPoll;
    private bool everLogged;
    private int lastAssignedCount = -1;

    /// <summary>The roles as last read; empty until Daedalus answers.</summary>
    public PartyRolesConfig Roles { get; } = new();

    public DaedalusRosterIPC()
        => this.getRosterJson = Service.PluginInterface.GetIpcSubscriber<string>("Daedalus.Party.GetRosterJson");

    /// <summary>Re-read the roster if it is time. Cheap and safe to call every frame.</summary>
    public void Update(DateTime now)
    {
        if (now - this.lastPoll < PollInterval)
            return;

        this.lastPoll = now;

        string json;
        try
        {
            json = this.getRosterJson.InvokeFunc();
        }
        catch
        {
            // Daedalus not loaded: keep what we had, so a roster that blinks out for one poll does not drop roles mid-pull.
            return;
        }

        try
        {
            this.Parse(json);
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, "Daedalus roster: could not parse, leaving roles as they were.");
        }
    }

    private void Parse(string json)
    {
        var parsed = PartyRoleRoster.Parse(json);

        this.Roles.Assignments.Clear();
        foreach (var (contentId, assignment) in parsed)
            this.Roles.Assignments[contentId] = assignment;

        if (this.Roles.Assignments.Count != this.lastAssignedCount || !this.everLogged)
        {
            this.lastAssignedCount = this.Roles.Assignments.Count;
            this.everLogged = true;
            Service.Log.Information($"Daedalus roster: {this.Roles.Assignments.Count} party role(s) assigned.");
        }
    }

    /// <summary>
    /// The role of an actor, found through its party slot: the assignment is keyed on content id, which only the
    /// party list carries.
    /// </summary>
    public PartyRolesConfig.Assignment AssignmentFor(PartyState party, Actor? actor)
    {
        if (actor == null || this.Roles.Assignments.Count == 0)
            return PartyRolesConfig.Assignment.Unassigned;

        for (var i = 0; i < PartyState.MaxSlots; ++i)
        {
            if (party.Slots[i].InstanceID == actor.InstanceID && party.Slots[i].ContentID != 0)
                return this.Roles[party.Slots[i].ContentID];
        }

        return PartyRolesConfig.Assignment.Unassigned;
    }
}
