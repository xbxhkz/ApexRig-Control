using ApexRig.Core.Amd;

namespace ApexRig.Core.Tests.Amd;

public class UmdTextTests
{
    [Fact]
    public void Plain_text() => UmdText.Decode([0x31, 0x00]).ShouldBe("1");

    [Fact]
    public void Terminated_text_round_trips()
    {
        byte[] raw = [0x31, 0x00, 0x00, 0x00];
        UmdText.Decode(raw).ShouldBe("1");
        UmdText.HasTerminator(raw).ShouldBeTrue();
        UmdText.Encode("1", withTerminator: true).ShouldBe(raw);
        UmdText.Encode("16", withTerminator: false).ShouldBe([0x31, 0x00, 0x36, 0x00]);
    }

    [Theory]
    [InlineData(new byte[] { 0x31 })]                 // odd length
    [InlineData(new byte[] { 0x01, 0x00 })]           // control character
    [InlineData(new byte[] { })]                       // empty
    [InlineData(new byte[] { 0x00, 0x00 })]           // terminator only
    [InlineData(new byte[] { 0x31, 0x00, 0x00, 0x00, 0x32, 0x00 })] // text after the terminator
    [InlineData(new byte[] { 0xE9, 0x00 })]           // not printable ASCII
    public void Not_text(byte[] raw) => UmdText.Decode(raw).ShouldBeNull();

    [Fact]
    public void Encode_rejects_non_ascii() => Should.Throw<ArgumentException>(() => UmdText.Encode("é", false));
}
