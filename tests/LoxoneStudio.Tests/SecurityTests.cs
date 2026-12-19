using System.Text;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class SecurityTests
{
    private static NativeProject Source() => NativeProject.Parse(Encoding.UTF8.GetBytes("""
        <ControlList Version="285"><C Type="Document" U="doc">
          <C Type="Permission" U="web" Title="Web" PT="3"/>
          <C Type="RightGroup" U="room" Title="Room" GT="1"/>
          <C Type="User" U="user" Title="User" UsR="0"><HP Secret="unchanged"/><PH NUM="0"/></C>
          <C Type="UserGroupCaption" U="groups"><C Type="UserGroup" U="group" Title="Group" Rights="1" User="user" UserGroups="">
            <PH NUM="1"><PRM REF="web" ACT="3"/></PH>
          </C></C>
        </C></ControlList>
        """));

    [Fact]
    public void EditsPreserveCredentialsAndReportPermissions()
    {
        var source = Source();
        var baseline = source.ReadSecurity();
        var desired = baseline.Select(p => p.Id == "user" ? p with { Permissions = new() { ["room"] = 3 } } : p).ToArray();
        var result = source.ApplySecurity(new(baseline, desired));
        Assert.Equal(3, result.ReadSecurity().Single(p => p.Id == "user").Permissions["room"]);
        Assert.Contains("Secret=\"unchanged\"", Encoding.UTF8.GetString(result.ToBytes()));
        Assert.DoesNotContain("unchanged", Encoding.UTF8.GetString((new SubgraphProgram([], [])
            { Security = new(baseline, desired) }).ToJson()));
        Assert.Contains(result.CompareTo(source), c => c.Change == "Access · Room");
        Assert.True(NativeProject.CanSee("web", baseline.Single(p => p.Id == "user"), baseline));
    }

    [Fact]
    public void ConflictsRequireReviewAndUnchangedConfigEditsSurvive()
    {
        var baseline = Source().ReadSecurity();
        var studio = baseline.Select(p => p.Id == "user" ? p with { Permissions = new() { ["room"] = 3 } } : p).ToArray();
        var config = baseline.Select(p => p.Id == "user" ? p with { Permissions = new() { ["web"] = 1 } } : p).ToArray();
        Assert.Throws<InvalidDataException>(() => NativeProject.MergeSecurity(new(baseline, studio), config));
        Assert.Equal(3, NativeProject.MergeSecurity(new(baseline, studio), config, _ => true)
            .Single(p => p.Id == "user").Permissions["room"]);
        Assert.Equal(1, NativeProject.MergeSecurity(new(baseline, studio), config, _ => false)
            .Single(p => p.Id == "user").Permissions["web"]);
    }

    [Fact]
    public void RejectsGroupCyclesAndHonoursRestrictions()
    {
        var source = Source();
        var baseline = source.ReadSecurity();
        var cyclic = baseline.Select(p => p.Group ? p with { Members = ["group"] } : p).ToArray();
        Assert.Throws<InvalidDataException>(() => source.ApplySecurity(new(baseline, cyclic)));
        var restricted = baseline.Select(p => p.Id == "user" ? p with { Permissions = new() { ["web"] = 16 } } : p).ToArray();
        Assert.False(NativeProject.CanSee("web", restricted.Single(p => p.Id == "user"), restricted));
    }

    [Fact]
    public void NewGroupCanContainUsersAndPermissions()
    {
        var source = Source();
        var baseline = source.ReadSecurity();
        var desired = baseline.Append(new SecurityPrincipal("new", "New group", true, ["user"],
            new() { ["room"] = 3 })).ToArray();
        var group = source.ApplySecurity(new(baseline, desired)).ReadSecurity().Single(p => p.Id == "new");
        Assert.Equal(["user"], group.Members);
        Assert.Equal(3, group.Permissions["room"]);
    }

    [Fact]
    public void EffectiveAccessIncludesParentsAndDirectRestrictions()
    {
        var directory = Source().ReadSecurity();
        var user = directory.Single(p => !p.Group);
        Assert.Equal(1, NativeProject.Access("web", user, directory));
        var restricted = user with { Permissions = new() { ["web"] = 16 } };
        Assert.Equal(-1, NativeProject.Access("web", restricted, directory));
        var group = directory.Single(p => p.Group) with { Permissions = new() { ["web"] = 16 } };
        Assert.Equal(-1, NativeProject.Access("web", user, [user, group]));
    }

    [Fact]
    public void RoomRestrictionBlocksCategoryAndDirectGrantsForGroupAndMember()
    {
        var directory = Source().ReadSecurity();
        var user = directory.Single(p => !p.Group);
        var group = directory.Single(p => p.Group) with
        {
            Permissions = new() { ["room"] = 16, ["category"] = 3, ["web"] = 3 }
        };
        directory = [user, group];
        var light = new SecurityTarget("light", "Light", "Functions", null)
            { RoomTarget = "room", CategoryTarget = "category" };
        foreach (var principal in directory)
            Assert.Equal(-1, NativeProject.ControlAccess(light, principal, directory));
        var direct = user with { Permissions = new() { ["light"] = 3 } };
        Assert.Equal(-1, NativeProject.ControlAccess(light, direct, [direct, group]));
        var openRoom = group with { Permissions = new() { ["category"] = 3, ["web"] = 3 } };
        Assert.Equal(1, NativeProject.ControlAccess(light, user, [user, openRoom]));
        var restricted = user with { Permissions = new() { ["light"] = 16 } };
        Assert.Equal(-1, NativeProject.ControlAccess(light, restricted, [restricted, openRoom]));
    }

    [Fact]
    public void ResetFunctionAssignmentsPreservesScopesAndProtectedGroups()
    {
        var user = new SecurityPrincipal("u", "User", false, [], new()
            { ["light"] = 16, ["heat"] = 3, ["room"] = 3, ["category"] = 16, ["web"] = 3 });
        var group = new SecurityPrincipal("g", "Full access", true, ["u"], new() { ["light"] = 3 }) { FullAccess = true };
        SecurityTarget[] targets = [new("light", "Light", "Functions", null), new("heat", "Heat", "Functions", null),
            new("room", "Room", "Rooms", null), new("category", "Category", "Categories", null), new("web", "Web", "Rights", 3)];
        var reset = NativeProject.ResetFunctionPermissions([user, group], targets);
        Assert.False(reset[0].Permissions.ContainsKey("light"));
        Assert.False(reset[0].Permissions.ContainsKey("heat"));
        Assert.Equal(3, reset[0].Permissions["room"]);
        Assert.Equal(16, reset[0].Permissions["category"]);
        Assert.Equal(3, reset[0].Permissions["web"]);
        Assert.Same(group, reset[1]);
        Assert.True(user.Permissions.ContainsKey("light"));
    }

    [Fact]
    public void InspectorPreservesSeparateMembershipPathsAndDetectsCycles()
    {
        var user = new SecurityPrincipal("u", "User", false, [], new());
        var a = new SecurityPrincipal("a", "A", true, ["u", "b"], new());
        var b = new SecurityPrincipal("b", "B", true, ["u", "a"], new());
        var (paths, truncated) = NativeProject.PermissionPaths(user, [user, a, b]);
        Assert.False(truncated);
        Assert.Contains(paths, p => p.Cycle);
        Assert.Contains(paths, p => p.Principals.Select(x => x.Id).SequenceEqual(["u", "a"]));
        Assert.Contains(paths, p => p.Principals.Select(x => x.Id).SequenceEqual(["u", "b"]));
        Assert.Equal("Restricted (16)", NativeProject.PermissionValue(16));
        Assert.Equal("Unknown (64)", NativeProject.PermissionValue(64));
    }

    [Fact]
    public void InspectorResultShowsInheritedRestrictionOverAllow()
    {
        var user = new SecurityPrincipal("u", "User", false, [], new() { ["category"] = 3 });
        var group = new SecurityPrincipal("g", "Group", true, ["u"], new() { ["category"] = 16 });
        Assert.Equal(-1, NativeProject.Access("category", user, [user, group]));
        Assert.Equal(-1, NativeProject.Access("category", user, [user, group], true));
    }

    [Fact]
    public void OriginalProjectCanStageAndRoundTripOnePermission()
    {
        string? path = Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE");
        if (string.IsNullOrEmpty(path)) return;
        var source = NativeProject.Load(path);
        var baseline = source.ReadSecurity();
        var targets = source.SecurityTargets();
        Assert.Contains(targets, t => t.Kind == "Functions" && t.RoomTarget != null && t.CategoryTarget != null);
        var user = baseline.First(p => !p.Group);
        var room = targets.First(t => t.Kind == "Rooms");
        int value = user.Permissions.GetValueOrDefault(room.Id) == 3 ? 1 : 3;
        var desired = baseline.Select(p => p.Id == user.Id
            ? p with { Permissions = new(p.Permissions) { [room.Id] = value } } : p).ToArray();
        var result = source.ApplySecurity(new(baseline, desired));
        Assert.Equal(value, result.ReadSecurity().Single(p => p.Id == user.Id).Permissions[room.Id]);
        Assert.Empty(result.Index.Problems);
        Assert.Contains(result.CompareTo(source), c => c.Page == "Users & groups" && c.Change.StartsWith("Access"));
    }
}
