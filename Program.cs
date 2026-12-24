global using static BitFab.KW1281Test.Program;
using BitFab.KW1281Test.Cluster;
using BitFab.KW1281Test.EDC15;
using BitFab.KW1281Test.Interface;
using BitFab.KW1281Test.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

[assembly: InternalsVisibleTo("BitFab.KW1281Test.Tests")]

namespace BitFab.KW1281Test;

class Program
{
    public static ILog Log { get; private set; } = new ConsoleLog();

    internal static List<string> CommandAndArgs { get; private set; } = [];

    static void Main(string[] args)
    {
        try
        {
            Log = new FileLog("KW1281Test.log");

            CommandAndArgs.Add(
                Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]));
            CommandAndArgs.AddRange(args);

            var tester = new Program();
            tester.Run(args);
        }
        catch (UnableToProceedException)
        {
        }
        catch (Exception ex)
        {
            Log.WriteLine($"Caught: {ex.GetType()} {ex.Message}");
            Log.WriteLine($"Unhandled exception: {ex}");
        }
        finally
        {
            Log.Close();
        }
    }

    void Run(string[] args)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write("KW1281Test: Yesterday's diagnostics...");
        Thread.Sleep(2000);
        Console.WriteLine("Today.");
        Thread.Sleep(2000);
        Console.ResetColor();
        Console.WriteLine();

        var version = GetType().GetTypeInfo().Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        Log.WriteLine($"Version {version} (https://github.com/gmenounos/kw1281test/releases)");
        Log.WriteLine($"Command Line: {string.Join(' ', CommandAndArgs)}");
        Log.WriteLine($"OSVersion: {Environment.OSVersion}");
        Log.WriteLine($".NET Version: {Environment.Version}");
        Log.WriteLine($"Culture: {CultureInfo.InstalledUICulture}");

        if (args.Length < 4)
        {
            ShowUsage();
            return;
        }

        try
        {
            // This seems to increase the accuracy of our timing loops
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.RealTime;
        }
        catch(Win32Exception)
        {
            // Ignore if we don't have permission to increase our priority
        }

        string portName = args[0];
        var baudRate = int.Parse(args[1]);
        int controllerAddress = int.Parse(args[2], NumberStyles.HexNumber);
        var command = args[3];
        uint? address = null;
        uint? length = null;
        int? dumpBaud = null;
        bool dumpFlash = true;
        bool dumpEeprom = true;
        byte value = 0;
        int softwareCoding = 0;
        int workshopCode = 0;
        byte channel = 0;
        ushort channelValue = 0;
        ushort? login = null;
        byte groupNumber = 0;
        int bank = 0;
        string? marelliArray = null;
        bool allowBoot = false;
        var addressValuePairs = new List<KeyValuePair<ushort, byte>>();
        bool verbose = false; // Verbose output for some commands

        if (string.Compare(command, "ReadEeprom", ignoreCase: true) == 0 ||
            string.Compare(command, "ReadRAM", ignoreCase: true) == 0 ||
            string.Compare(command, "ReadROM", ignoreCase: true) == 0 ||
            string.Compare(command, "WriteRAM", ignoreCase: true) == 0)
        {
            if (args.Length < 5)
            {
                ShowUsage();
                return;
            }

            address = Utils.ParseUint(args[4]);
        }
        else if (string.Compare(command, "DumpEeprom", ignoreCase: true) == 0 &&
            (controllerAddress is (int)ControllerAddress.Airbag or (int)ControllerAddress.Cluster) &&
            args.Length == 5)
        {
            // Short form for Airbag/Cluster: DumpEeprom FILENAME -> dump the entire EEPROM
            _filename = args[4];
        }
        else if (string.Compare(command, "WriteMarelliEeprom", ignoreCase: true) == 0)
        {
            if (args.Length != 5)
            {
                ShowUsage();
                return;
            }

            _filename = args[4];
        }
        else if (string.Compare(command, "WriteMarelliFlash", ignoreCase: true) == 0)
        {
            for (int i = 4; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--array", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length)
                    {
                        ShowUsage();
                        return;
                    }

                    marelliArray = args[++i];
                }
                else if (string.Equals(args[i], "--baud", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length)
                    {
                        ShowUsage();
                        return;
                    }

                    var parsed = Utils.ParseUint(args[++i]);
                    if (parsed != 9600 && parsed != 19200 && parsed != 38400)
                    {
                        Log.WriteLine("--baud must be 9600, 19200 or 38400.");
                        return;
                    }

                    dumpBaud = (int)parsed;
                }
                else if (string.Equals(args[i], "--allow-boot", StringComparison.OrdinalIgnoreCase))
                {
                    allowBoot = true;
                }
                else if (_filename is null)
                {
                    _filename = args[i];
                }
                else
                {
                    ShowUsage();
                    return;
                }
            }

            if (_filename is null || marelliArray is null)
            {
                Log.WriteLine("WriteMarelliFlash requires <FILENAME> and --array <0|1|2|3|all>.");
                ShowUsage();
                return;
            }
        }
        else if (string.Compare(command, "DumpMarelliAgdEeprom", ignoreCase: true) == 0 &&
            args.Length is 5 or 6)
        {
            _filename = args[4];

            if (args.Length is 6)
            {
                if (string.Equals(args[5], "--verbose", StringComparison.OrdinalIgnoreCase))
                {
                    verbose = true;
                }
                else
                {
                    ShowUsage();
                    return;
                }
            }
        }
        else if ((string.Compare(command, "DumpRBxMem", ignoreCase: true) == 0 ||
            string.Compare(command, "DumpRBxMemOdd", ignoreCase: true) == 0) &&
            (controllerAddress is (int)ControllerAddress.Cluster) &&
            args.Length == 5)
        {
            // Short form for Cluster: DumpRBxMem/DumpRBxMemOdd FILENAME -> dump the entire EEPROM
            _filename = args[4];
        }
        else if (string.Compare(command, "DumpMarelliFlash", ignoreCase: true) == 0)
        {
            for (int i = 4; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--baud", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length)
                    {
                        ShowUsage();
                        return;
                    }

                    var parsed = Utils.ParseUint(args[i + 1]);
                    if (parsed != 9600 && parsed != 19200 && parsed != 38400)
                    {
                        Log.WriteLine("--baud must be 9600, 19200 or 38400.");
                        return;
                    }

                    dumpBaud = (int)parsed;
                    i++;
                }
                else if (_filename is null)
                {
                    _filename = args[i];
                }
                else
                {
                    ShowUsage();
                    return;
                }
            }
        }
        else if (string.Compare(command, "DumpS12H256", ignoreCase: true) == 0)
        {
            bool selectFlash = false;
            bool selectEeprom = false;
            for (int i = 4; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--flash", StringComparison.OrdinalIgnoreCase))
                {
                    selectFlash = true;
                }
                else if (string.Equals(args[i], "--eeprom", StringComparison.OrdinalIgnoreCase))
                {
                    selectEeprom = true;
                }
                else if (_filename is null)
                {
                    _filename = args[i];
                }
                else
                {
                    ShowUsage();
                    return;
                }
            }

            // Neither flag, or both: dump both. One flag: dump only that part.
            dumpFlash = selectFlash || !selectEeprom;
            dumpEeprom = selectEeprom || !selectFlash;
        }
        else if (string.Compare(command, "DumpS12H256Eeprom", ignoreCase: true) == 0)
        {
            if (args.Length > 5)
            {
                ShowUsage();
                return;
            }

            if (args.Length == 5)
            {
                _filename = args[4];
            }
        }
        else if (string.Compare(command, "DumpMarelliMem", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpEeprom", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpMem", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpRam", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpS12H256Ram", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpRBxMem", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpRBxMemOdd", ignoreCase: true) == 0 ||
                 string.Compare(command, "DumpRom", ignoreCase: true) == 0)
        {
            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }

            address = Utils.ParseUint(args[4]);
            length = Utils.ParseUint(args[5]);

            if (args.Length > 6)
            {
                _filename = args[6];
            }
        }
        else if (string.Compare(command, "DumpVdoNecRomHigh", ignoreCase: true) == 0)
        {
            if (args.Length > 4)
            {
                _filename = args[4];
            }

            if (args.Length > 5)
            {
                address = Utils.ParseUint(args[5]);
            }
        }
        else if (string.Compare(command, "DumpVdoBank", ignoreCase: true) == 0)
        {
            if (args.Length < 5)
            {
                ShowUsage();
                return;
            }

            var bankValue = Utils.ParseUint(args[4]);
            if (bankValue is < 1 or > 7)
            {
                Log.WriteLine(
                    "DumpVdoBank: BANK must be 1..7 (the V599 firmware uses ABR 1, 2 and 3).");
                return;
            }

            bank = (int)bankValue;

            if (args.Length > 5)
            {
                _filename = args[5];
            }

            if (args.Length > 6)
            {
                address = Utils.ParseUint(args[6]);
            }
        }
        else if (string.Compare(command, "WriteEeprom", ignoreCase: true) == 0)
        {
            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }

            address = Utils.ParseUint(args[4]);
            value = (byte)Utils.ParseUint(args[5]);
        }
        else if (string.Compare(command, "LoadEeprom", ignoreCase: true) == 0)
        {
            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }

            address = Utils.ParseUint(args[4]);
            _filename = args[5];
        }
#if false
        else if (string.Compare(command, "ClearCrashData", ignoreCase: true) == 0)
        {
            // Optional argument: fill byte (default 0xFF)
            if (args.Length >= 5)
            {
                value = (byte)Utils.ParseUint(args[4]);
            }
            else
            {
                value = 0xFF;
            }
        }
#endif
        else if (string.Compare(command, "SetSoftwareCoding", ignoreCase: true) == 0)
        {
            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }

            softwareCoding = (int)Utils.ParseUint(args[4]);
            if (softwareCoding > 32767)
            {
                Log.WriteLine("SoftwareCoding cannot be greater than 32767.");
                return;
            }
            workshopCode = (int)Utils.ParseUint(args[5]);
            if (workshopCode > 99999)
            {
                Log.WriteLine("WorkshopCode cannot be greater than 99999.");
                return;
            }
        }
        else if (string.Compare(command, "DumpEdc15Eeprom", ignoreCase: true) == 0)
        {
            if (args.Length < 4)
            {
                ShowUsage();
                return;
            }

            if (args.Length > 4)
            {
                _filename = args[4];
            }
        }
        else if (string.Compare(command, "WriteEdc15Eeprom", ignoreCase: true) == 0)
        {
            // WriteEdc15Eeprom ADDRESS1 VALUE1 [ADDRESS2 VALUE2 ... ADDRESSn VALUEn]

            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }
           
            if (!ParseAddressesAndValues([.. args.Skip(4)], out addressValuePairs))
            {
                ShowUsage();
                return;
            }

            var dateString = DateTime.Now.ToString("s").Replace(':', '-');
            _filename = $"EDC15_EEPROM_{dateString}.bin";
        }
        else if (string.Compare(command, "LoadEdc15Eeprom", ignoreCase: true) == 0)
        {
            // Args in any order (same convention as DumpEdc15Flash): the numeric token is the
            // optional START address (default 0), the other token is the required FILENAME.
            if (args.Length < 5)
            {
                ShowUsage();
                return;
            }

            _filename = null;
            foreach (var a in args.Skip(4))
            {
                if (Utils.TryParseUint(a, out var start))
                {
                    address = start;
                }
                else
                {
                    _filename = a;
                }
            }
            if (_filename == null)
            {
                ShowUsage();
                return;
            }
            address ??= 0;
        }
        else if (string.Compare(command, "AdaptationRead", ignoreCase: true) == 0)
        {
            if (args.Length < 5)
            {
                ShowUsage();
                return;
            }

            channel = byte.Parse(args[4]);

            if (args.Length > 5)
            {
                login = ushort.Parse(args[5]);
            }
        }
        else if (
            string.Compare(command, "AdaptationSave", ignoreCase: true) == 0 ||
            string.Compare(command, "AdaptationTest", ignoreCase: true) == 0)
        {
            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }

            channel = byte.Parse(args[4]);
            channelValue = ushort.Parse(args[5]);

            if (args.Length > 6)
            {
                login = ushort.Parse(args[6]);
            }
        }
        else if (
            string.Compare(command, "BasicSetting", ignoreCase: true) == 0 ||
            string.Compare(command, "GroupRead", ignoreCase: true) == 0)
        {
            if (args.Length < 5)
            {
                ShowUsage();
                return;
            }

            groupNumber = byte.Parse(args[4]);
        }
        else if (
            string.Compare(command, "FindLogins", ignoreCase: true) == 0)
        {
            if (args.Length < 5)
            {
                ShowUsage();
                return;
            }

            login = ushort.Parse(args[4]);
        }
        else if (string.Compare(command, "WriteEepromAudiC5", ignoreCase: true) == 0)
        {
            if (args.Length < 6)
            {
                ShowUsage();
                return;
            }

            address = Utils.ParseUint(args[4]);
            _filename = args[5];
        }

        using var @interface = OpenPort(portName, baudRate);
        var tester = new Tester(@interface, controllerAddress);
        
        switch (command.ToLower())
        {
            case "autoscan":
                AutoScan(@interface);
                return;

            case "dumpedc15flash":
                // Self-connecting (Edc15FlashVM does its own wakeup + loader upload), so it runs
                // here, before the KW1281 wakeup below.
                tester.DumpEdc15Flash(
                    Edc15FlashVM.Variant.V, ParseFlashFilename(args),
                    flashSpeed: ParseFlashSpeed(args));
                return;

            case "dumpedc15flashboot":
                // Boot mode: a lower-level 28800-baud path that requires the ECU to be physically
                // placed into boot mode before power-up. Edc15BootModeVM does its own handshake.
                tester.DumpEdc15FlashBoot(args.Length > 4 ? args[4] : null);
                return;

            case "dumpmarelliagdeeprom":
                {
                    using var cluster = new MarelliAgdCluster(@interface, verbose);
                    cluster.DumpEeprom(_filename!);
                }
                return;

            case "dumprbxmem":
                tester.DumpRBxMem(address, length, _filename);
                tester.EndCommunication();
                return;

            case "dumprbxmemodd":
                tester.DumpRBxMem(address, length, _filename, evenParityWakeup: false);
                tester.EndCommunication();
                return;

            case "getskc":
                tester.GetSkc();
                tester.EndCommunication();
                return;

            case "loadedc15flash":
                {
                    // Args in any order (same convention as DumpEdc15Flash): the filename is the token
                    // that isn't a SPEED/full/noverify keyword; the rest are optional modifiers.
                    var lfFile = ParseFlashFilename(args);
                    if (lfFile == null)
                    {
                        ShowUsage();
                        return;
                    }

                    var lfArgs = args.Skip(4).Select(a => a.ToLowerInvariant()).ToList();
                    tester.LoadEdc15Flash(
                        Edc15FlashVM.Variant.V, lfFile,
                        forceFullWrite: lfArgs.Contains("full"),
                        flashSpeed: ParseFlashSpeed(args),
                        verify: !(lfArgs.Contains("noverify") || lfArgs.Contains("unverified")));
                    return;
                }

            case "loadedc15flashboot":
                if (args.Length < 5)
                {
                    ShowUsage();
                    return;
                }
                tester.LoadEdc15FlashBoot(args[4]);
                return;

            case "dumpedc16flash":
                // Self-connecting (Edc16FlashVM runs its own ISO14230 fast-init), like the EDC15
                // flash commands above.
                tester.ReadFlashEdc16(ParseFlashFilename(args), ParseEdc16FlashSpeed(args));
                return;

            case "loadedc16flash":
            {
                var lf16 = ParseFlashFilename(args);
                if (lf16 == null)
                {
                    ShowUsage();
                    return;
                }

                var lf16Args = args.Skip(4).Select(a => a.ToLowerInvariant()).ToList();
                tester.WriteFlashEdc16(
                    lf16,
                    confirmChecksumCorrection: message =>
                    {
                        Console.Write($"{message} Correct them now? [y/N] ");
                        var key = Console.ReadKey();
                        Console.WriteLine();
                        return key.Key == ConsoleKey.Y;
                    },
                    allowUnverifiedChecksum:
                        lf16Args.Contains("unverified") || lf16Args.Contains("noverify"),
                    forceFullWrite: lf16Args.Contains("full"),
                    fastInitPrime: lf16Args.Contains("fastinit"),
                    speed: ParseEdc16FlashSpeed(args));
                return;
            }

            case "togglerb4mode":
                tester.ToggleRB4Mode();
                tester.EndCommunication();
                return;

            case "writeeepromaudic5":
                tester.WriteEepromAudiC5(address!.Value, _filename!);
                tester.EndCommunication();
                return;

            default:
                break;
        }

        // Fast init is opt-in and only for the group read on a later CAN-init EDC16 (see WakeUpAny);
        // every other command, and any EDC15, uses the normal 5-baud slow init.
        var groupReadFastInit =
            string.Equals(command, "groupread", StringComparison.OrdinalIgnoreCase) &&
            args.Any(a => string.Equals(a, "fastinit", StringComparison.OrdinalIgnoreCase));
        EcuSession session = tester.WakeUpAny(tryFastInit: groupReadFastInit);
        ControllerInfo? ecuInfo = session.Kw1281;

        // The diagnostic commands below run over either protocol via their *Any(session)
        // overloads; a KW1281-only command is rejected cleanly if the controller answered KWP2000.
        var kwp2000SharedCommands = new HashSet<string>
        {
            "readident", "readfaultcodes", "clearfaultcodes", "groupread", "basicsetting",
            "actuatortest", "adaptationread", "adaptationtest", "adaptationsave",
            "setsoftwarecoding", "reset"
        };
        if (session.IsKwp2000 && !kwp2000SharedCommands.Contains(command.ToLower()))
        {
            Log.WriteLine(
                $"Command '{command}' is not available over KWP2000 -- this controller answered " +
                $"KWP2000, and '{command}' is a KW1281-only operation.");
            tester.EndCommunication();
            return;
        }

        switch (command.ToLower())
        {
            case "actuatortest":
                tester.ActuatorTestAny(session);
                break;

            case "adaptationread":
                tester.AdaptationReadAny(session, channel, login, ecuInfo?.WorkshopCode ?? 0);
                break;

            case "adaptationsave":
                tester.AdaptationSaveAny(session, channel, channelValue, login, ecuInfo?.WorkshopCode ?? 0);
                break;

            case "adaptationtest":
                tester.AdaptationTestAny(session, channel, channelValue, login, ecuInfo?.WorkshopCode ?? 0);
                break;

            case "basicsetting":
                tester.BasicSettingAny(session, groupNumber);
                break;

            case "clarionvwpremium4safecode":
                tester.ClarionVWPremium4SafeCode();
                break;

#if false
            case "clearcrashdata":
                tester.ClearCrashData(value);
                break;
#endif

            case "clearfaultcodes":
                tester.ClearFaultCodesAny(session);
                break;

            case "delcovwpremium5safecode":
                tester.DelcoVWPremium5SafeCode();
                break;

            case "dumpccmrom":
                tester.DumpCcmRom(_filename);
                break;

            case "dumpedc15eeprom":
            {
                var eeprom = tester.ReadWriteEdc15Eeprom(_filename);
                Edc15VM.DisplayEepromInfo(eeprom);
            }
                break;

            case "dumpeeprom":
                tester.DumpEeprom(address, length, ecuInfo!, _filename);
                break;

            case "dumpmarelliflash":
                tester.DumpMarelliFlash(ecuInfo!, _filename, dumpBaud);
                return;

            case "writemarellieeprom":
                tester.WriteMarelliEeprom(ecuInfo!, _filename!);
                return;

            case "writemarelliflash":
                tester.WriteMarelliFlash(ecuInfo!, _filename!, marelliArray!, dumpBaud, allowBoot);
                return;

            case "dumpmarellimem":
                tester.DumpMarelliMem(address, length, ecuInfo!, _filename);
                return;

            case "dumpmem":
                tester.DumpMem(address!.Value, length!.Value, _filename, ecuInfo!);
                break;

            case "dumpram":
                tester.DumpRam(address!.Value, length!.Value, _filename);
                break;

            case "dumprom":
                tester.DumpRom(address!.Value, length!.Value, _filename);
                break;

            case "dumps12h256":
                tester.DumpS12H256(ecuInfo!, _filename, dumpFlash, dumpEeprom);
                break;

            case "dumps12h256eeprom":
                tester.DumpS12H256Eeprom(ecuInfo!, _filename);
                break;

            case "dumps12h256ram":
                tester.DumpS12H256Ram(address!.Value, length!.Value, ecuInfo!, _filename);
                break;

            case "dumpvdobank":
                tester.DumpVdoBank(bank, (int)(address ?? 0), _filename);
                break;

            case "dumpvdonecrom":
                tester.DumpVdoNecRom(_filename);
                break;

            case "dumpvdonecromhigh":
                tester.DumpVdoNecRomHigh(_filename, (int)(address ?? 0));
                break;

            case "findlogins":
                tester.FindLogins(login!.Value, ecuInfo!.WorkshopCode);
                break;

            case "getclusterid":
                tester.GetClusterId();
                break;

            case "groupread":
                tester.GroupReadAny(session, groupNumber);
                break;

            case "loadedc15eeprom":
            {
                // No pre-write dump: ask the loader for a post-write, pre-reboot read-back and show
                // that (what's actually on the ECU now).
                byte[]? postWrite = null;
                tester.LoadEdc15Eeprom(
                    (uint)address!, _filename!, onPostWriteReadback: img => postWrite = img);
                if (postWrite is { Length: 512 })
                {
                    Edc15VM.DisplayEepromInfo(postWrite);
                }
            }
                break;

            case "loadeeprom":
                tester.LoadEeprom(address!.Value, ecuInfo!, _filename!);
                break;

            case "mapeeprom":
                tester.MapEeprom(_filename);
                break;

            case "readeeprom":
                tester.ReadEeprom(address!.Value, ecuInfo!);
                break;

            case "readram":
                tester.ReadRam(address!.Value);
                break;

            case "readrom":
                tester.ReadRom(address!.Value);
                break;

            case "readfaultcodes":
                tester.ReadFaultCodesAny(session);
                break;

            case "readident":
                tester.ReadIdentAny(session);
                break;

            case "readsoftwareversion":
                tester.ReadSoftwareVersion();
                break;

            case "reset":
                tester.ResetAny(session);
                break;

            case "setsoftwarecoding":
                tester.SetSoftwareCodingAny(session, softwareCoding, workshopCode);
                break;

            case "writeedc15eeprom":
                tester.ReadWriteEdc15Eeprom(_filename, addressValuePairs);
                break;

            case "writeeeprom":
                tester.WriteEeprom(address!.Value, value, ecuInfo!);
                break;

            case "writeram":
                tester.WriteRam(address!.Value, value);
                break;

            default:
                ShowUsage();
                break;
        }

        tester.EndCommunication();
    }

    private static void AutoScan(IInterface @interface)
    {
        var kwp1281Addresses = new List<string>();
        var kwp2000Addresses = new List<string>();
        foreach (var evenParity in new bool[] { false, true })
        {
            var parity = evenParity ? "(EvenParity)" : "";
            for (var address = 0; address < 0x80; address++)
            {
                var tester = new Tester(@interface, address);
                try
                {
                    Log.WriteLine($"Attempting to wake up controller at address {address:X}{parity}...");
                    tester.Kwp1281Wakeup(evenParity, failQuietly: true);
                    tester.EndCommunication();
                    kwp1281Addresses.Add($"{address:X}{parity}");
                }
                catch (UnableToProceedException)
                {
                }
                catch (UnexpectedProtocolException)
                {
                    kwp2000Addresses.Add($"{address:X}{parity}");
                }
            }
        }

        Log.WriteLine($"AutoScan Results:");
        Log.WriteLine($"KWP1281: {string.Join(' ', kwp1281Addresses)}");
        Log.WriteLine($"KWP2000: {string.Join(' ', kwp2000Addresses)}");
    }

    /// <summary>
    /// Accept a series of string values in the format:
    /// ADDRESS1 VALUE1 [ADDRESS2 VALUE2 ... ADDRESSn VALUEn]
    ///     ADDRESS = EEPROM address in decimal (0-511) or hex ($00-$1FF)
    ///     VALUE = Value to be stored at address in decimal (0-255) or hex ($00-$FF)
    /// </summary>
    /// <summary>
    /// Picks an EDC15 flash <see cref="EDC15.Edc15FlashVM.FlashSpeed"/> out of the command args
    /// (a "Low"/"Medium"/"High" token anywhere after the command), defaulting to Medium.
    /// </summary>
    /// <summary>
    /// The EDC15 flash link speed from the command args (a "Low"/"Medium"/"High" token anywhere
    /// after the command), defaulting to Medium. Used as-is -- the speed is not capped by cable type.
    /// </summary>
    private static EDC15.Edc15FlashVM.FlashSpeed ParseFlashSpeed(string[] args)
    {
        foreach (var a in args.Skip(4))
        {
            if (string.Equals(a, "low", StringComparison.OrdinalIgnoreCase))
                return EDC15.Edc15FlashVM.FlashSpeed.Low;
            if (string.Equals(a, "medium", StringComparison.OrdinalIgnoreCase))
                return EDC15.Edc15FlashVM.FlashSpeed.Medium;
            if (string.Equals(a, "high", StringComparison.OrdinalIgnoreCase))
                return EDC15.Edc15FlashVM.FlashSpeed.High;
        }
        return EDC15.Edc15FlashVM.FlashSpeed.Medium;
    }

    private static EDC16.Edc16FlashVM.FlashSpeed ParseEdc16FlashSpeed(string[] args)
    {
        foreach (var a in args.Skip(4))
        {
            if (string.Equals(a, "low", StringComparison.OrdinalIgnoreCase))
                return EDC16.Edc16FlashVM.FlashSpeed.Low;
            if (string.Equals(a, "medium", StringComparison.OrdinalIgnoreCase))
                return EDC16.Edc16FlashVM.FlashSpeed.Medium;
            if (string.Equals(a, "high", StringComparison.OrdinalIgnoreCase))
                return EDC16.Edc16FlashVM.FlashSpeed.High;
        }
        return EDC16.Edc16FlashVM.FlashSpeed.Medium;
    }

    /// <summary>
    /// The filename among the command args: the first token that isn't a speed/flag keyword. Used by
    /// DumpEdc15Flash (optional output) and LoadEdc15Flash (required input); returns null if none.
    /// </summary>
    private static string? ParseFlashFilename(string[] args)
    {
        foreach (var a in args.Skip(4))
        {
            switch (a.ToLowerInvariant())
            {
                case "low":
                case "medium":
                case "high":
                case "full":
                case "noverify":
                case "unverified":
                    continue;
                default:
                    return a;
            }
        }
        return null;
    }

    internal static bool ParseAddressesAndValues(
        List<string> addressesAndValues,
        out List<KeyValuePair<ushort, byte>> addressValuePairs)
    {
        addressValuePairs = [];

        if (addressesAndValues.Count % 2 != 0)
        {
            return false;
        }

        for (var i = 0; i < addressesAndValues.Count; i += 2)
        {
            uint address;
            var valueToParse = addressesAndValues[i];
            try
            {
                address = Utils.ParseUint(valueToParse);
            }
            catch (Exception)
            {
                Log.WriteLine($"Invalid address (bad format): {valueToParse}.");
                return false;
            }

            if (address > 0x1FF)
            {
                Log.WriteLine($"Invalid address (too large): {valueToParse}.");
                return false;
            }

            uint value;
            valueToParse = addressesAndValues[i + 1];
            try
            {
                value = Utils.ParseUint(valueToParse);
            }
            catch (Exception)
            {
                Log.WriteLine($"Invalid value (bad format): {valueToParse}.");
                return false;
            }

            if (value > 0xFF)
            {
                Log.WriteLine($"Invalid value (too large): {valueToParse}.");
                return false;
            }

            addressValuePairs.Add(new KeyValuePair<ushort, byte>((ushort)address, (byte)value));
        }

        return true;
    }

    /// <summary>
    /// Opens the serial port.
    /// </summary>
    /// <param name="portName">
    /// Either the device name of a serial port (e.g. COM1, /dev/tty23)
    /// or an FTDI USB->Serial device serial number (2 letters followed by 6 letters/numbers).
    /// </param>
    /// <param name="baudRate"></param>
    /// <returns></returns>
    private static IInterface OpenPort(string portName, int baudRate)
    {
        try
        {
            IInterface @interface;

            if (Regex.IsMatch(portName.ToUpper(), @"\A[A-Z0-9]{8}\Z"))
            {
                Log.WriteLine($"Opening FTDI serial port {portName}");
                @interface = new FtdiInterface(portName, baudRate);
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                portName.StartsWith("/dev/", StringComparison.CurrentCultureIgnoreCase))
            {
                Log.WriteLine($"Opening Linux serial port {portName}");
                @interface = new LinuxInterface(portName, baudRate);
            }
            else
            {
                Log.WriteLine($"Opening Generic serial port {portName}");
                @interface = new GenericInterface(portName, baudRate);
            }

            // Many KKL cables power/enable their K-line transceiver off the DTR line.
            // Pulse it low then high so the transceiver gets a clean power-on reset
            // before we start the wakeup sequence, regardless of whatever state a
            // previous tool/process left the line in.
            @interface.SetDtr(false);
            Thread.Sleep(300);
            @interface.SetDtr(true);
            Thread.Sleep(300);

            return @interface;
        }
        catch (Exception ex) when (
            ex is FileNotFoundException or UnauthorizedAccessException or IOException)
        {
            var availablePorts = SerialPort.GetPortNames();
            Log.WriteLine($"Unable to open port {portName}: {ex.Message}");
            Log.WriteLine(
                availablePorts.Length > 0
                    ? $"Available ports: {string.Join(", ", availablePorts)}"
                    : "No serial ports were detected on this system.");
            throw new UnableToProceedException();
        }
    }

    private static void ShowUsage()
    {
        Log.WriteLine("""
Usage: KW1281Test PORT BAUD ADDRESS COMMAND [args]
                
PORT = COM1|COM2|etc. (Windows)
    /dev/ttyXXXX (Linux)
    AABBCCDD (macOS/Linux FTDI cable serial number)
BAUD = 10400|9600|etc.
ADDRESS = Controller address, e.g. 1 (ECU), 17 (cluster), 46 (CCM), 56 (radio)
COMMAND =
    ActuatorTest
    AdaptationRead CHANNEL [LOGIN]
        CHANNEL = Channel number (0-99)
        LOGIN = Optional login (0-65535)
    AdaptationSave CHANNEL VALUE [LOGIN]
        CHANNEL = Channel number (0-99)
        VALUE = Channel value (0-65535)
        LOGIN = Optional login (0-65535)
    AdaptationTest CHANNEL VALUE [LOGIN]
        CHANNEL = Channel number (0-99)
        VALUE = Channel value (0-65535)
        LOGIN = Optional login (0-65535)
    AutoScan
    BasicSetting GROUP
        GROUP = Group number (0-255)
        (Group 0: Raw controller data)
    ClarionVWPremium4SafeCode
    ClearFaultCodes
    DelcoVWPremium5SafeCode
    DumpEdc15Eeprom [FILENAME]
        FILENAME = Optional filename
    DumpEdc15Flash [SPEED] [FILENAME]
        SPEED = Low | Medium | High (default Medium)
        FILENAME = Optional output filename
    DumpEdc15FlashBoot [FILENAME]
        FILENAME = Optional output filename
        (Boot mode: ECU must be physically in boot mode before power-up; fixed 28800 baud)
    DumpEdc16Flash [SPEED] [FILENAME]
        SPEED = Low | Medium | High (default Medium)
        FILENAME = Optional output filename
    DumpEeprom START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 0) or hex (e.g. 0x0)
        LENGTH = Number of bytes in decimal (e.g. 2048) or hex (e.g. 0x800)
        FILENAME = Optional filename
    DumpEeprom FILENAME
        (For Airbag/Cluster address only) Dumps the whole EEPROM (size
         auto-detected from ReadIdent).
    DumpMarelliAgdEeprom FILENAME [--verbose]
        (For Magneti Marelli AGD clusters only) Dumps the whole EEPROM (2KB).
        PORT must be an SLCAN device (e.g. CANable) wired to the cluster.
        BAUD and ADDRESS are ignored.
    DumpMarelliFlash [FILENAME] [--baud N]
        FILENAME = Optional filename
        --baud N = 9600 (default), 19200 or 38400
        (Dumps the cluster flash: eight 16 KB pages through the PPAGE window
         on 128 KB clusters, or $1000-$FFFF on 64 KB small-EEPROM clusters.)
    DumpMarelliMem START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 3072) or hex (e.g. 0xC00)
        LENGTH = Number of bytes in decimal (e.g. 1024) or hex (e.g. 0x400)
        FILENAME = Optional filename
    DumpMem START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 8192) or hex (e.g. 0x2000)
        LENGTH = Number of bytes in decimal (e.g. 65536) or hex (e.g. 0x10000)
        FILENAME = Optional filename
    DumpRam START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 8192) or hex (e.g. 0x2000)
        LENGTH = Number of bytes in decimal (e.g. 65536) or hex (e.g. 0x10000)
        FILENAME = Optional filename
    DumpRBxMem START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 66560) or hex (e.g. 0x10400)
        LENGTH = Number of bytes in decimal (e.g. 1024) or hex (e.g. 0x400)
        FILENAME = Optional filename
    DumpRom START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 8192) or hex (e.g. 0x2000)
        LENGTH = Number of bytes in decimal (e.g. 65536) or hex (e.g. 0x10000)
        FILENAME = Optional filename
    DumpS12H256 [FILENAME] [--flash] [--eeprom]
        FILENAME = Optional output filename
        --flash  = dump flash only
        --eeprom = dump EEPROM only
        (With neither or both flags, dumps both: flash to FILENAME and EEPROM
         to <name>_eeprom.bin. With one flag, FILENAME is that file.
         MC9S12H256 clusters: uploads a RAM copy service through KWP 0x0C
         and triggers it from the CAN0 TX interrupt. Dumps 256 KB flash and
         4 KB EEPROM, including the 0x03-protected EEPROM block.)
    DumpS12H256Eeprom [FILENAME]
        FILENAME = Optional filename
        (MC9S12H256 clusters: safe 0x03-only EEPROM read. Protected and
         register-overlaid ranges are left as 0xFF.)
    DumpS12H256Ram START LENGTH [FILENAME]
        START = Start address in decimal (e.g. 0) or hex (e.g. 0x0)
        LENGTH = Number of bytes in decimal or hex
        FILENAME = Optional filename
        (MC9S12H256 clusters: reads $0000-$2FFF via KWP title 0x01 without
         the VDO unlock. Protected RAM ranges are left as 0xFF.)
    DumpVdoBank BANK [FILENAME] [START]
        BANK = ABR bank to dump (1-7; the V599 firmware uses 1, 2 and 3)
        FILENAME = Optional filename (default vdo_bankN.bin)
        START = Optional 0x0000-0x7FFF offset; a non-zero start resumes FILENAME at its
                current length, so an interrupted dump continues where it stopped
        (V599LLA-lineage clusters: the custom memory service is 16-bit and runs with
         ABR=1, so 0x18000 and 0x28000 both read bank 1. This command writes a RAM stub,
         hijacks the custom dispatcher's saved continuation, sets ABR, and copies one
         256-byte page of the $8000-$FFFF window per run. Bench use only; no EEPROM or
         I/O is written and a power cycle recovers a wedged cluster.)
    DumpVdoNecRom [FILENAME] (default vdo_nec_rom.bin)
        FILENAME = Optional filename
    DumpVdoNecRomHigh [FILENAME] [START]
        FILENAME = Optional filename (default vdo_nec_rom_high.bin)
        START = Optional upper-bank offset in decimal or hex (default 0); a non-zero
                start resumes FILENAME at its current length, so an interrupted dump
                continues where it stopped
        (FIS clusters with a 128 KB µPD784038: reads 0x10000-0x1FFFF through a PRAM stub
         and the display task's saved return address. Bench use only; it hijacks one
         return address per chunk, restores it when it exits, and reads every chunk twice
         so the two passes must agree.)
    FindLogins LOGIN
        LOGIN = Known good login (0-65535)
    GetSKC
    GroupRead GROUP [fastinit]
        GROUP = Group number (0-255)
        (Group 0: Raw controller data)
        fastinit = Connect with an ISO 14230 fast init (only a later CAN-init EDC16 that
                   ignores a cold slow init needs this)
    LoadEdc15Eeprom [START] FILENAME
        (arguments may be given in any order)
        START = Optional EEPROM start address in decimal (0-511) or hex (0x00-0x1FF); default 0
        FILENAME = Name of file containing binary data to write into the EDC15 EEPROM
    LoadEdc15Flash [SPEED] [full] [noverify] FILENAME
        (arguments may be given in any order)
        FILENAME = Binary flash image to write
        SPEED = Low | Medium | High (default Medium)
        full = Write every sector (default: skip sectors whose checksum already matches)
        noverify = Skip the post-write per-sector checksum verify
    LoadEdc15FlashBoot FILENAME
        FILENAME = Binary flash image to write
        (Boot mode: ECU must be physically in boot mode before power-up; fixed 28800 baud)
    LoadEdc16Flash FILENAME [SPEED] [full] [unverified] [fastinit]
        (arguments may be given in any order)
        FILENAME = 2 MB binary flash image to write
        SPEED = Low | Medium | High (default Medium)
        full = Write every block (default: skip blocks whose checksum already matches)
        unverified = Skip the post-write checksum verify
        fastinit = Prime with an ISO 14230 fast init before the slow init (only a later
                   CAN-init EDC16 that ignores a cold slow init needs this)
    LoadEeprom START FILENAME
        START = Start address in decimal (e.g. 0) or hex (e.g. 0x0)
        FILENAME = Name of file containing binary data to load into EEPROM
    MapEeprom
    ReadFaultCodes
    ReadIdent
    ReadEeprom ADDRESS
        ADDRESS = Address in decimal (e.g. 4361) or hex (e.g. 0x1109)
    ReadRAM ADDRESS
        ADDRESS = Address in decimal (e.g. 4361) or hex (e.g. 0x1109)
    ReadROM ADDRESS
        ADDRESS = Address in decimal (e.g. 4361) or hex (e.g. 0x1109)
    ReadSoftwareVersion
    Reset
    SetSoftwareCoding CODING WORKSHOP
        CODING = Software coding in decimal (e.g. 4361) or hex (e.g. 0x1109)
        WORKSHOP = Workshop code in decimal (e.g. 4361) or hex (e.g. 0x1109)
    ToggleRB4Mode
    WriteEdc15Eeprom ADDRESS1 VALUE1 [ADDRESS2 VALUE2 ... ADDRESSn VALUEn]
        ADDRESS = EEPROM address in decimal (0-511) or hex (0x00-0x1FF)
        VALUE = Value to be stored in decimal (0-255) or hex (0x00-0xFF)
    WriteEeprom ADDRESS VALUE
        ADDRESS = Address in decimal (e.g. 4361) or hex (e.g. 0x1109)
        VALUE = Value in decimal (e.g. 138) or hex (e.g. 0x8A)
    WriteEepromAudiC5 ADDRESS FILENAME
        ADDRESS = Start address in decimal (e.g. 0) or hex (e.g. 0x0)
        FILENAME = File to write; ADDRESS + file size must be <= 2048
    WriteMarelliEeprom FILENAME
        (Writes and verifies a 2048-byte EEPROM image on 128 KB DG128A clusters.)
    WriteMarelliFlash FILENAME --array <0|1|2|3|all> [--baud 9600|19200|38400] [--allow-boot]
        FILENAME = 128 KB (131072 B) flash image to write
        --array  = Target 32 KB array (0=PPAGE 0+1, 1=2+3, 2=4+5, 3=6+7 boot, all)
        --baud   = Loader transfer speed after 0x6C handoff (default 38400)
        --allow-boot = Required to erase/write Array 3 (bootloader/vectors).
                       NOT RECOMMENDED (use at your own risk; interruption requires BDM recovery).
    WriteRAM ADDRESS VALUE
        ADDRESS = Address in decimal (e.g. 4361) or hex (e.g. 0x1109)
        VALUE = Value in decimal (e.g. 138) or hex (e.g. 0x8A)
""");
    }

    private string? _filename = null;
}
