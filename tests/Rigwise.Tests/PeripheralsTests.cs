using Rigwise.Core.Hardware;
using Xunit;

namespace Rigwise.Tests;

[Collection("loc")]
public class PeripheralsTests
{
    [Theory]
    [InlineData("Keyboard", "HID Keyboard Device", @"HID\VID_046D", PeripheralKind.Keyboard)]
    [InlineData("Mouse", "HID-compliant mouse", @"HID\VID_1532", PeripheralKind.Mouse)]
    [InlineData("HIDClass", "HID-compliant game controller", @"HID\VID_054C", PeripheralKind.Controller)]
    [InlineData("XnaComposite", "Xbox 360 Controller for Windows", @"USB\VID_045E", PeripheralKind.Controller)]
    [InlineData("AudioEndpoint", "Headphones (Arctis 7)", @"SWD\MMDEVAPI", PeripheralKind.Audio)]
    [InlineData("Camera", "Logitech BRIO", @"USB\VID_046D", PeripheralKind.Camera)]
    [InlineData("Monitor", "LG ULTRAGEAR", @"DISPLAY\GSM5B7F", PeripheralKind.Monitor)]
    [InlineData("PrintQueue", "HP LaserJet", @"SWD\PRINTENUM", PeripheralKind.Printer)]
    [InlineData("Bluetooth", "WH-1000XM4", @"BTHENUM\DEV_AABBCCDDEEFF\8&1&0&BLUETOOTHDEVICE_AABBCCDDEEFF", PeripheralKind.Bluetooth)]
    [InlineData("Bluetooth", "iPhone de Dinis", @"BTHLE\DEV_7AD7BBD5FF6E\8&3212B1D2&0&7AD7BBD5FF6E", PeripheralKind.Bluetooth)]
    [InlineData("DiskDrive", "SanDisk Ultra USB Device", @"USBSTOR\DISK&VEN_SANDISK", PeripheralKind.Storage)]
    public void Classifies_real_peripherals(string cls, string name, string id, PeripheralKind expected) =>
        Assert.Equal(expected, Peripherals.Classify(cls, name, id));

    [Theory]
    [InlineData("HIDClass", "HID-compliant vendor-defined device", @"HID\X")]
    [InlineData("HIDClass", "HID-compliant consumer control device", @"HID\X")]
    [InlineData("PrintQueue", "Microsoft Print to PDF", @"SWD\PRINTENUM")]
    [InlineData("DiskDrive", "Samsung SSD 980", @"SCSI\DISK")]
    [InlineData("Bluetooth", "Microsoft Bluetooth Enumerator", @"BTH\MS_BTHBRB")]
    // serviços de um aparelho emparelhado (vistos num PC real): não são aparelhos
    [InlineData("Bluetooth", "JBL Flip 6 Avrcp Transport", @"BTHENUM\{0000110C-0000-1000-8000-00805F9B34FB}_LOCALMFG&005D\8&31D23981&0&F85C7E575069_C00000000")]
    [InlineData("Bluetooth", "Service Discovery Service", @"BTHENUM\{00001000-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&760A\8&31D23981&0&5C5284382CE9_C00000000")]
    [InlineData("Bluetooth", "Generic Access Profile", @"BTHLEDEVICE\{00001800-0000-1000-8000-00805F9B34FB}_7AD7BBD5FF6E\9&30873683&0&0001")]
    [InlineData("PrintQueue", "Fila de Impressão de Raiz", @"SWD\PRINTENUM\PRINTQUEUES")]
    [InlineData("System", "PCI Express Root Port", @"PCI\VEN_8086")]
    [InlineData("Keyboard", "", @"HID\X")]
    [InlineData("", "lixo", "")]
    public void Ignores_noise_and_internal_parts(string cls, string name, string id) =>
        Assert.Null(Peripherals.Classify(cls, name, id));

    [Fact]
    public void Duplicates_are_grouped_and_problems_first()
    {
        var list = Peripherals.Build(new[]
        {
            new PnpRaw("HID Keyboard Device", @"HID\A", "Keyboard", "(Standard keyboards)", 0),
            new PnpRaw("HID Keyboard Device", @"HID\B", "Keyboard", "(Standard keyboards)", 0),
            new PnpRaw("Logitech BRIO", @"USB\VID_046D", "Camera", "Logitech", 28),
            new PnpRaw("Xbox Controller", @"USB\VID_045E", "XnaComposite", "Microsoft", 45), // desligado: não é erro
        });
        Assert.Equal(3, list.Count);
        Assert.Equal(PeripheralKind.Camera, list[0].Kind);
        Assert.NotNull(list[0].Problem);
        Assert.True(list[0].Usb);
        var kb = list.Single(p => p.Kind == PeripheralKind.Keyboard);
        Assert.Equal(2, kb.Count);
        Assert.Null(kb.Manufacturer); // "(Standard keyboards)" não é um fabricante
        Assert.Null(list.Single(p => p.Kind == PeripheralKind.Controller).Problem);
    }

    [Fact]
    public void Empty_input_is_empty_list() => Assert.Empty(Peripherals.Build(Array.Empty<PnpRaw>()));

    [Fact]
    public async Task List_honours_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Peripherals.ListAsync(cts.Token));
    }
}
