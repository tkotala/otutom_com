using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

public class LogStoreTests
{
    [Fact]
    public void DeviceTag_Sanitizes_Name_Like_Android()
    {
        Assert.Equal("Tomášův-telefon", LogStore.DeviceTag("Tomášův telefon"));
        Assert.Equal("My-Phone-1", LogStore.DeviceTag("  My/Phone: #1  "));
        Assert.Equal("a-b__", LogStore.DeviceTag("--a//b__--"));
        Assert.Equal("notes_otutom-01", LogStore.DeviceTag("notes_otutom-01"));
        Assert.Equal("", LogStore.DeviceTag("///"));
        Assert.Equal(new string('a', 40), LogStore.DeviceTag(new string('a', 50)));
    }

    [Fact]
    public void DeviceTag_Empty_Uses_MachineName()
    {
        string sanitizedMachine = LogStore.DeviceTag(Environment.MachineName);
        Assert.Equal(sanitizedMachine, LogStore.DeviceTag(""));
        Assert.Equal(sanitizedMachine, LogStore.DeviceTag("   "));
    }
}
