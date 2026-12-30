using NotesOtuTom.Core.Net;
using Xunit;

namespace NotesOtuTom.Core.Tests;

public class BleIdTests
{
    [Fact]
    public void RemoteMacIsTheOtherDevice()
    {
        const string own = "BluetoothLE#BluetoothLE2c:6d:c1:34:75:3c-";
        Assert.Equal("47:AA:D7:21:88:19", BleId.RemoteMac(own + "47:aa:d7:21:88:19"));
        Assert.NotEqual(BleId.RemoteMac(own + "47:aa:d7:21:88:19"), BleId.RemoteMac(own + "56:44:bf:a9:68:e1"));
        Assert.Equal("47:AA:D7:21:88:19", BleId.RemoteMac("47-aa-d7-21-88-19"));
        Assert.Equal("", BleId.RemoteMac("?"));
        Assert.Equal("", BleId.RemoteMac(null));
    }
}
