using Klippyface.Server.Services;

namespace Klippyface.Server.Tests;

/// <summary>Whether a config of some size suits a board: boards without PSRAM can't take much.</summary>
public class ConfigSizeCheckTests
{
    private static readonly NodeMemory NoPsram = new(150_000, 300_000, null, null);
    private static readonly NodeMemory TwoMegabytes = new(200_000, 340_000, 1_700_000, 2_087_967);

    [Fact]
    public void A_small_config_suits_every_board()
    {
        Assert.Null(ConfigSizeCheck.Check(20_000, "esp32dev", NoPsram));
        Assert.Null(ConfigSizeCheck.Check(20_000, "esp32s3-ws-touch-lcd128", TwoMegabytes));
    }

    [Fact]
    public void A_board_without_psram_cant_load_more_than_about_32_kb()
    {
        var warning = ConfigSizeCheck.Check(134_000, "esp32dev", NoPsram);

        Assert.Equal("error", warning!.Level);
        Assert.Contains("130 KB", warning.Message);
    }

    [Fact]
    public void A_board_without_psram_is_warned_as_it_nears_that()
    {
        Assert.Equal("warning", ConfigSizeCheck.Check(28_000, "esp32c3", NoPsram)!.Level);
        Assert.Equal("error", ConfigSizeCheck.Check(40_000, "esp32c3", NoPsram)!.Level);
    }

    [Fact]
    public void A_board_with_psram_takes_long_animations()
    {
        Assert.Null(ConfigSizeCheck.Check(134_000, "esp32s3-ws-touch-lcd128", TwoMegabytes));
        Assert.Equal("warning", ConfigSizeCheck.Check(900_000, "esp32s3-ws-touch-lcd128", TwoMegabytes)!.Level);
    }

    [Fact]
    public void The_limit_is_32_kb_without_psram_and_a_third_of_the_spare_psram_with_it()
    {
        Assert.Equal(32 * 1024, ConfigSizeCheck.Limit("esp32dev", NoPsram));
        Assert.Equal((2_087_967 - 512 * 1024) / 3, ConfigSizeCheck.Limit("esp32s3-ws-touch-lcd128", TwoMegabytes));
    }

    [Theory]
    [InlineData("esp32s3-ws-lcd169", true)]
    [InlineData("esp32dev", false)]
    [InlineData("esp32c3", false)]
    [InlineData("", false)]
    public void An_offline_node_is_judged_by_its_board(string board, bool psram)
    {
        Assert.Equal(psram, ConfigSizeCheck.HasPsram(board, memory: null));
        // Once it reports, what it says wins
        Assert.True(ConfigSizeCheck.HasPsram("esp32dev", TwoMegabytes));
        Assert.False(ConfigSizeCheck.HasPsram("esp32s3-ws-lcd169", NoPsram));
    }
}
