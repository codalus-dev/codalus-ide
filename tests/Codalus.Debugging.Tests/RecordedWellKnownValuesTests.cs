using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using Codalus.Debugging.Host.NetFx;

namespace Codalus.Debugging.Tests;

/// <summary>
/// Step Back's decimals, DateTimes and TimeSpans (the 1.4 QA pass): their fields are private and laid out as the
/// runtime likes, so a recorded one showed as <c>{System.Decimal}</c>. They read as the Variables window shows them live.
/// </summary>
public sealed class RecordedWellKnownValuesTests
{
    private static RecordedNamed Named(string fullName) => new(fullName, fullName, null!, default, IsValueType: true);

    // A value's bytes as the runtime holds it, which is what the recorder copies.
    private static byte[] BytesOf<T>(T value)
        where T : struct => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref value)).ToArray();

    [Theory]
    [InlineData("12.50")]
    [InlineData("-0.001")]
    [InlineData("79228162514264337593543950335")]
    [InlineData("0")]
    public void A_decimal_reads_as_its_number_with_its_scale(string text)
    {
        var value = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal((text, "decimal"), RecordedValues.WellKnown(BytesOf(value), Named("System.Decimal")));
    }

    [Fact]
    public void A_date_and_a_time_span_read_as_in_the_Variables_window()
    {
        var date = new DateTime(2026, 12, 17, 13, 44, 43, DateTimeKind.Local).AddTicks(1607265);
        Assert.Equal(("{2026-12-17 13:44:43.1607265}", "System.DateTime"), RecordedValues.WellKnown(BytesOf(date), Named("System.DateTime")));
        Assert.Equal(("{1.02:03:04.5000000}", "System.TimeSpan"), RecordedValues.WellKnown(BytesOf(new TimeSpan(1, 2, 3, 4, 500)), Named("System.TimeSpan")));
    }

    [Fact]
    public void Bytes_that_arent_one_and_other_types_are_left_to_the_struct_reader()
    {
        var bad = new byte[16];
        bad[0] = 1; // flags' low bits are always zero
        Assert.Null(RecordedValues.WellKnown(bad, Named("System.Decimal")));
        Assert.Null(RecordedValues.WellKnown(new byte[8], Named("System.Decimal"))); // too short
        Assert.Null(RecordedValues.WellKnown(new byte[16], Named("App.Money")));
        Assert.Null(RecordedValues.WellKnown(new byte[16], new RecordedPrimitive(PrimitiveTypeCode.Int64, "long")));
    }
}
