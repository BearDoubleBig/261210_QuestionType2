using FX3UMonitor.Plc;

namespace FX3UMonitor.Tests;

public sealed class Fx3uPlcClientTests
{
    [Fact]
    public void BuildReadYCommand_MatchesSpecification()
    {
        byte[] command = Fx3uPlcClient.BuildReadYCommand();
        Assert.Equal("02 30 30 30 41 30 30 32 03 36 36", Fx3uPlcClient.FormatHex(command));
    }

    [Fact]
    public void BuildReadXCommand_MatchesSpecification()
    {
        byte[] command = Fx3uPlcClient.BuildReadXCommand();
        Assert.Equal("02 30 30 30 38 30 30 32 03 35 44", Fx3uPlcClient.FormatHex(command));
    }

    [Theory]
    [InlineData(0, true, "02 37 30 30 30 35 03 46 46")]   // Y0 ON
    [InlineData(0, false, "02 38 30 30 30 35 03 30 30")]  // Y0 OFF
    [InlineData(1, true, "02 37 30 31 30 35 03 30 30")]   // Y1 ON
    [InlineData(1, false, "02 38 30 31 30 35 03 30 31")]  // Y1 OFF
    [InlineData(2, true, "02 37 30 32 30 35 03 30 31")]   // Y2 ON
    [InlineData(2, false, "02 38 30 32 30 35 03 30 32")]  // Y2 OFF
    [InlineData(3, true, "02 37 30 33 30 35 03 30 32")]   // Y3 ON
    [InlineData(3, false, "02 38 30 33 30 35 03 30 33")]  // Y3 OFF
    [InlineData(4, true, "02 37 30 34 30 35 03 30 33")]   // Y4 ON
    [InlineData(4, false, "02 38 30 34 30 35 03 30 34")]  // Y4 OFF
    [InlineData(5, true, "02 37 30 35 30 35 03 30 34")]   // Y5 ON
    [InlineData(5, false, "02 38 30 35 30 35 03 30 35")]  // Y5 OFF
    [InlineData(6, true, "02 37 30 36 30 35 03 30 35")]   // Y6 ON
    [InlineData(6, false, "02 38 30 36 30 35 03 30 36")]  // Y6 OFF
    [InlineData(7, true, "02 37 30 37 30 35 03 30 36")]   // Y7 ON
    [InlineData(7, false, "02 38 30 37 30 35 03 30 37")]  // Y7 OFF
    [InlineData(8, true, "02 37 30 38 30 35 03 30 37")]   // Y10 ON
    [InlineData(8, false, "02 38 30 38 30 35 03 30 38")]  // Y10 OFF
    [InlineData(9, true, "02 37 30 39 30 35 03 30 38")]   // Y11 ON
    [InlineData(9, false, "02 38 30 39 30 35 03 30 39")]  // Y11 OFF
    [InlineData(10, true, "02 37 30 41 30 35 03 31 30")]  // Y12 ON
    [InlineData(10, false, "02 38 30 41 30 35 03 31 31")] // Y12 OFF
    [InlineData(11, true, "02 37 30 42 30 35 03 31 31")]  // Y13 ON
    [InlineData(11, false, "02 38 30 42 30 35 03 31 32")] // Y13 OFF
    [InlineData(12, true, "02 37 30 43 30 35 03 31 32")]  // Y14 ON
    [InlineData(12, false, "02 38 30 43 30 35 03 31 33")] // Y14 OFF
    [InlineData(13, true, "02 37 30 44 30 35 03 31 33")]  // Y15 ON
    [InlineData(13, false, "02 38 30 44 30 35 03 31 34")] // Y15 OFF
    [InlineData(14, true, "02 37 30 45 30 35 03 31 34")]  // Y16 ON
    [InlineData(14, false, "02 38 30 45 30 35 03 31 35")] // Y16 OFF
    [InlineData(15, true, "02 37 30 46 30 35 03 31 35")]  // Y17 ON
    [InlineData(15, false, "02 38 30 46 30 35 03 31 36")] // Y17 OFF
    public void BuildForceYCommand_All32CommandsMatchSpecification(int index, bool turnOn, string expectedHex)
    {
        byte[] command = Fx3uPlcClient.BuildForceYCommand(index, turnOn);
        Assert.Equal(expectedHex, Fx3uPlcClient.FormatHex(command));
    }

    [Fact]
    public void ParseIoResponse_Example5584WithValidChecksum_DecodesExpectedBits()
    {
        // ASCII "5584":
        // 5 -> bit0 (4), bit2 (6) ON
        // 5 -> bit0 (0), bit2 (2) ON
        // 8 -> bit3 (17 -> index 15) ON
        // 4 -> bit2 (12 -> index 10) ON
        // Checksum: (0x35 + 0x35 + 0x38 + 0x34 + 0x03) & 0xFF = 0xD9 -> 'D'(0x44), '9'(0x39)
        byte[] frame = [0x02, 0x35, 0x35, 0x38, 0x34, 0x03, 0x44, 0x39];

        bool[] states = Fx3uPlcClient.ParseIoResponse(frame, validateChecksum: true);

        Assert.Equal(16, states.Length);
        int[] expectedOn = [0, 2, 4, 6, 10, 15]; // 0, 2, 4, 6, 12(idx 10), 17(idx 15)
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal(expectedOn.Contains(i), states[i]);
        }
    }

    [Fact]
    public void ParseIoResponse_InvalidChecksum_ThrowsWhenValidationEnabled()
    {
        byte[] frame = [0x02, 0x35, 0x35, 0x38, 0x34, 0x03, 0x43, 0x33];

        Assert.Throws<FormatException>(() => Fx3uPlcClient.ParseIoResponse(frame, validateChecksum: true));

        bool[] states = Fx3uPlcClient.ParseIoResponse(frame, validateChecksum: false);
        Assert.True(states[0]);
        Assert.True(states[2]);
        Assert.True(states[4]);
        Assert.True(states[6]);
        Assert.True(states[10]); // Y12 / X12
        Assert.True(states[15]); // Y17 / X17
    }

    [Fact]
    public void ParseIoResponse_AllOffAndAllOn_DecodesCorrectly()
    {
        byte[] allOff = Fx3uPlcClient.BuildFrame("0000");
        byte[] allOn = Fx3uPlcClient.BuildFrame("FFFF");

        Assert.All(Fx3uPlcClient.ParseIoResponse(allOff), state => Assert.False(state));
        Assert.All(Fx3uPlcClient.ParseIoResponse(allOn), state => Assert.True(state));
    }

    [Theory]
    [InlineData("Y", 0, "Y0")]
    [InlineData("Y", 7, "Y7")]
    [InlineData("Y", 8, "Y10")]
    [InlineData("Y", 15, "Y17")]
    [InlineData("X", 0, "X0")]
    [InlineData("X", 15, "X17")]
    public void GetOctalPointName_ReturnsExpectedLabel(string prefix, int index, string expected)
    {
        Assert.Equal(expected, Fx3uPlcClient.GetOctalPointName(prefix, index));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(16)]
    public void BuildForceYCommand_OutOfRangeIndex_Throws(int invalidIndex)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Fx3uPlcClient.BuildForceYCommand(invalidIndex, true));
    }
}
