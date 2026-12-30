using EveMultiPreview.Services;
using System.Collections.Generic;

namespace EveMultiPreview.Tests;

public class ChineseAlertTests
{
    private const string Stamp = "[ 2026.01.01 00:00:01 ] ";
    private const string Npc = "<localized hint=\"Example NPC\">示例怪";
    private const string Neut = "(combat) <color=0xffe57f7f><b>12 GJ</b><color=0x77ffffff><font size=10>能量中和</font><b><color=0xffffffff>" + Npc + "</b>";
    private const string Jam = "(combat) <color=0xffffffff><b>" + Npc + "</b>的<color=0x77ffffff><font size=10>装备</font>";
    private const string Hit = "(combat) <color=0xffcc0000><b>47</b> <color=0x77ffffff><font size=10>来自</font> <b><color=0xffffffff>";

    [Theory]
    [InlineData(Neut, "neutralized:critical")]
    [InlineData(Jam + "<color=0xffffffff><b>正在干扰</b><color=0x77ffffff><font size=10>你</font>", "jammed:warning")]
    [InlineData(Jam + "令<color=0x77ffffff><font size=10>你的</font><color=0xffffffff><b>目标锁定丢失</b>", "jammed:warning")]
    [InlineData("(notify) 所有无人机正在返回无人机挂舱", "drones_returning:info")]
    public void OptionalEventsRequireEnable(string line, string expected)
    {
        using var log = new GoldenLog(headerKey: "收听者");
        Assert.Empty(log.Game(Stamp + line));
        log.Monitor.SetEnabledAlertTypes(new Dictionary<string, bool> { [expected.Split(':')[0]] = true });
        Assert.Contains("alert:" + expected, log.Game(Stamp + line));
    }

    [Theory]
    [InlineData("(combat) " + Npc + "完全没有打中你", "attack:critical")]
    [InlineData("(combat) <font size=10>来自</font> <b>" + Npc + "</b> <b>试图跃迁扰频</b>你！", "warp_scramble:critical")]
    [InlineData("(combat) <font size=10></font> <b>" + Npc + "</b> <b>试图跃迁扰断</b>你！", "warp_scramble:critical")]
    [InlineData("(notify) 由于附近的<localized hint=\"Stargate\">星门的影响，你的隐形状态已解除。", "decloak:critical")]
    [InlineData("(notify) 采矿激光器自动关闭", "mine_module_stopped:info")]
    [InlineData("(notify) 跟随示例跃迁", "follow_warp:warning")]
    [InlineData("(notify) 重新集合在示例周围", "regroup:warning")]
    [InlineData("(question) 示例邀请你加入舰队，是否接受？", "fleet_invite:warning")]
    [InlineData("(None) 示例邀请你进行对话。", "convo_request:warning")]
    public void RecognizesChineseMessages(string line, string expected)
    {
        using var log = new GoldenLog(headerKey: "收听者");
        Assert.Contains("alert:" + expected, log.Game(Stamp + line));
    }

    [Fact]
    public void PveFiltersNpcButNotPlayer()
    {
        using var log = new GoldenLog(pveMode: true);
        Assert.Empty(log.Game(Stamp + "(combat) " + Npc + "完全没有打中你"));
        Assert.Empty(log.Game(Stamp + "(combat) " + Npc + "试图跃迁扰断你！"));
        Assert.Contains("alert:attack:critical", log.Game(Stamp + "(combat) Pilot完全没有打中你 - 激光器"));
        Assert.Equal(new[] { "damage_in:npc" }, log.Game(Stamp + Hit + Npc + "</b><font size=10> - 导弹"));
        Assert.Contains("alert:attack:critical", log.Game(Stamp + Hit + "<b>Ship</b> [ABC] Pilot</b><font size=10> - 导弹"));
    }

    [Fact]
    public void OtherTargetsAndOutgoingMissDoNotRaiseAttack()
    {
        using var log = new GoldenLog();
        int misses = 0;
        log.Monitor.OutgoingMiss += _ => misses++;
        Assert.Empty(log.Game(Stamp + "(combat) 你的<localized hint=\"Laser II\">激光器 II完全没有打中" + Npc,
            Stamp + "(combat) 你试图跃迁扰断其他人！", Stamp + "(combat) 示例试图跃迁扰频其他人！"));
        Assert.Equal(1, misses);
    }
}
