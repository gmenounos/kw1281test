using BitFab.KW1281Test.Interface;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BitFab.KW1281Test.CANBus;

/// <summary>
/// Sends and receives CAN frames from an slcan serial interface like CANable (https://canable.io/)
/// </summary>
internal sealed class SlCanInterface : ISlCanInterface
{
    public void Open()
    {
        lock (_writeSync)
        {
            ThrowIfClosed();
            if (_isOpen)
            {
                return;
            }

            _channelTimer.Restart();
            if (_usesCommandAcknowledgements)
            {
                SendDirectCommandUnlocked("O", ExpectedSerialReply.Acknowledgement, queueIncomingFrames: true);
            }
            else
            {
                WriteCommand("O");
            }

            _isOpen = true;
            _stopReader = false;
            _serialPort.ReadTimeout = 250;
            _readerThread = new Thread(ReaderLoop)
            {
                IsBackground = true,
                Name = "CAN frame reader"
            };
            _readerThread.Start();
        }
    }

    public CanFrame? ReadFramesUntilMatch(
        Predicate<CanFrame> predicate)
    {
        ThrowIfReaderFailed();

        lock (_queueSync)
        {
            while (_queuedFrames.Count > 0)
            {
                var frame = _queuedFrames[0];
                _queuedFrames.RemoveAt(0);
                if (predicate(frame))
                {
                    return frame;
                }
            }
        }

        return null;
    }

    public CanFrame[] ReadFrames()
    {
        ThrowIfReaderFailed();
        lock (_queueSync)
        {
            var frames = _queuedFrames.ToArray();
            _queuedFrames.Clear();
            return frames;
        }
    }

    public void WriteFrame(CanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(frame.Data);
        if (frame.Id > 0x7ff)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frame), "Standard CAN IDs must be from 0x000 through 0x7FF.");
        }
        if (frame.Data.Length > 8)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frame), "A standard CAN frame can contain at most 8 data bytes.");
        }

        var command = $"t{frame.Id:X3}{frame.Data.Length}{Convert.ToHexString(frame.Data)}";
        lock (_writeSync)
        {
            ThrowIfClosed();
            ThrowIfReaderFailed();
            if (!_isOpen)
            {
                throw new InvalidOperationException("The CAN channel is not open.");
            }

            if (_usesCommandAcknowledgements)
            {
                SendReaderCommandUnlocked(command, ExpectedSerialReply.TransmitAcknowledgement);
            }
            else
            {
                WriteCommand(command);
            }
        }

        LogSentFrame(frame);
    }

    public void Close()
    {
        lock (_writeSync)
        {
            if (_closed)
            {
                return;
            }

            try
            {
                if (_isOpen)
                {
                    if (_usesCommandAcknowledgements)
                    {
                        SendReaderCommandUnlocked("C", ExpectedSerialReply.Acknowledgement);
                    }
                    else
                    {
                        WriteCommand("C");
                    }
                }
            }
            finally
            {
                _isOpen = false;
                _stopReader = true;

                if (_readerThread is not null && _readerThread != Thread.CurrentThread)
                {
                    if (!_readerThread.Join(TimeSpan.FromMilliseconds(500)))
                    {
                        _readerThread.Join(TimeSpan.FromSeconds(1));
                    }
                }

                _closed = true;
            }
        }
    }

    public void Dispose() => Close();

    private static string GetBitRateCommand(int canBitRate) => canBitRate switch
    {
        10_000 => "S0",
        20_000 => "S1",
        50_000 => "S2",
        100_000 => "S3",
        125_000 => "S4",
        250_000 => "S5",
        500_000 => "S6",
        800_000 => "S7",
        1_000_000 => "S8",
        _ => throw new ArgumentOutOfRangeException(
            nameof(canBitRate), canBitRate, "CAN bit rate must be a standard Lawicel rate.")
    };

    private static bool Accepts(ExpectedSerialReply expectedReply, string text) => expectedReply switch
    {
        ExpectedSerialReply.Acknowledgement => text.Length == 0,
        ExpectedSerialReply.TransmitAcknowledgement => text is "z",
        _ => false
    };

    private bool ProbeCommandReplyStyleUnlocked()
    {
        var commandTimer = Stopwatch.StartNew();
        try
        {
            WriteCommand("C");
            WriteCommand("V");

            while (true)
            {
                var response = ReadSerialLine(commandTimer);
                var text = response.Text;

                if (response.IsBell
                    || text.Length == 0
                    || text is "C" or "V"
                    || LooksLikeSlcanFrame(text)
                    || text.All(IsHexDigit))
                {
                    continue;
                }
                else if (text.Length == 5 &&
                    text[0] is 'V' &&
                    text.AsSpan(1).ToArray().All(IsHexDigit))
                {
                    // Classic Slcan
                    return true;
                }
                else if (Matches(text, "github.com/normaldotcom/canable2"))
                {
                    // https://github.com/normaldotcom/canable2-fw
                    return false;
                }
                else if (Matches(text, "canable-fw"))
                {
                    return false;
                }
                else if (Matches(text, "+Board:"))
                {
                    // https://netcult.ch/elmue/CANable%20Firmware%20Update/#Slcan_Version_Info
                    return false;
                }
                else
                {
                    throw new SlcanProtocolException($"Unexpected version response '{response.Text}'.");
                }
            }
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                "Timed out waiting for the CAN firmware version.", exception);
        }

        static bool Matches(string text, string contains)
        {
            return text.Contains(contains, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SendInitializationCommandUnlocked(string command)
    {
        if (_usesCommandAcknowledgements)
        {
            SendDirectCommandUnlocked(command, ExpectedSerialReply.Acknowledgement);
        }
        else
        {
            WriteCommand(command);
        }
    }

    private static bool IsHexDigit(char character) =>
        character is >= '0' and <= '9'
            or >= 'A' and <= 'F'
            or >= 'a' and <= 'f';

    private void SendDirectCommandUnlocked(
        string command,
        ExpectedSerialReply expectedReply,
        bool queueIncomingFrames = false)
    {
        var commandTimer = Stopwatch.StartNew();
        try
        {
            WriteCommand(command);
            while (true)
            {
                var response = ReadSerialLine(commandTimer);
                if (response.IsBell)
                {
                    throw new SlcanProtocolException(
                        $"The CAN adapter rejected '{command}'.");
                }
                if (string.Equals(response.Text, command, StringComparison.Ordinal))
                {
                    continue;
                }
                if (Accepts(expectedReply, response.Text))
                {
                    return;
                }
                if (LooksLikeSlcanFrame(response.Text))
                {
                    if (queueIncomingFrames)
                    {
                        QueueIncomingFrame(response.Text, response.ReceivedTimeStamp);
                    }
                    continue;
                }

                throw new SlcanProtocolException(
                    $"Unexpected response '{response.Text}' after '{command}'.");
            }
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                $"Timed out waiting for the response to '{command}'.", exception);
        }
    }

    private void SendReaderCommandUnlocked(string command, ExpectedSerialReply expectedReply)
    {
        var pending = new PendingSerialReply(command, expectedReply, new ManualResetEventSlim());
        lock (_pendingReplySync)
        {
            if (_pendingReply is not null)
            {
                pending.Signal.Dispose();
                throw new InvalidOperationException(
                    "A serial command is already waiting for a response.");
            }
            _pendingReply = pending;
        }

        try
        {
            WriteCommand(command);
            if (!pending.Signal.Wait(_commandTimeout))
            {
                ThrowIfReaderFailed();
                throw new TimeoutException(
                    $"Timed out waiting for the response to '{command}'.");
            }
            if (pending.Failure is not null)
            {
                throw pending.Failure;
            }
        }
        finally
        {
            lock (_pendingReplySync)
            {
                if (ReferenceEquals(_pendingReply, pending))
                {
                    _pendingReply = null;
                }
            }
            pending.Signal.Dispose();
        }
    }

    private void WriteCommand(string command)
    {
        var bytes = Encoding.ASCII.GetBytes(command + '\r');
        _serialPort.WriteBytesRaw(bytes);
    }

    private SerialLine ReadSerialLine(Stopwatch? commandTimer = null)
    {
        var line = new List<byte>(64);
        while (true)
        {
            if (commandTimer is not null)
            {
                var remaining = _commandTimeout - commandTimer.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new TimeoutException();
                }
                _serialPort.ReadTimeout = Math.Max(1, (int)Math.Ceiling(remaining.TotalMilliseconds));
            }

            var value = _serialPort.ReadByte();
            if (value < 0)
            {
                throw new EndOfStreamException(
                    "The CAN serial stream ended before a line terminator was received.");
            }
            if (value == 0x07)
            {
                return new SerialLine(string.Empty, IsBell: true, GetElapsedChannelTime());
            }
            if (value == 0x0d)
            {
                return new SerialLine(
                    Encoding.ASCII.GetString(CollectionsMarshal.AsSpan(line)),
                    IsBell: false,
                    GetElapsedChannelTime());
            }
            if (value == 0x0a)
            {
                continue;
            }
            if (line.Count >= 512)
            {
                throw new InvalidDataException(
                    "A CAN response exceeded 512 bytes without a CR terminator.");
            }
            line.Add((byte)value);
        }
    }

    private void ReaderLoop()
    {
        try
        {
            while (!_stopReader)
            {
                SerialLine response;
                try
                {
                    response = ReadSerialLine();
                }
                catch (TimeoutException)
                {
                    continue;
                }

                if (TryCompletePendingReply(response))
                {
                    continue;
                }
                if (response.IsBell)
                {
                    throw new SlcanProtocolException(
                        "The CAN adapter sent an unsolicited error response.");
                }
                if (LooksLikeSlcanFrame(response.Text))
                {
                    QueueIncomingFrame(response.Text, response.ReceivedTimeStamp);
                }
                else if (response.Text.Length > 0
                         && (_usesCommandAcknowledgements || response.Text != "z"))
                {
                    throw new SlcanProtocolException(
                        $"Unexpected CAN response '{response.Text}'.");
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                            or InvalidOperationException
                                            or ObjectDisposedException
                                            or SlcanProtocolException
                                            or FormatException)
        {
            if (!_stopReader)
            {
                FailReader(exception);
            }
        }
    }

    private bool TryCompletePendingReply(SerialLine response)
    {
        lock (_pendingReplySync)
        {
            var pending = _pendingReply;
            if (pending is null)
            {
                return false;
            }
            if (!response.IsBell && string.Equals(response.Text, pending.Command, StringComparison.Ordinal))
            {
                return true;
            }
            if (response.IsBell)
            {
                pending.Failure = new SlcanProtocolException($"The CAN adapter rejected '{pending.Command}'.");
                pending.Signal.Set();
                return true;
            }
            if (Accepts(pending.ExpectedReply, response.Text))
            {
                pending.Signal.Set();
                return true;
            }
            if (LooksLikeSlcanFrame(response.Text))
            {
                return false;
            }

            pending.Failure = new SlcanProtocolException(
                $"Unexpected response '{response.Text}' while waiting for '{pending.Command}'.");
            pending.Signal.Set();
            return true;
        }
    }

    private static bool LooksLikeSlcanFrame(string text) =>
        text.Length > 0 && text[0] is 't' or 'T' or 'r' or 'R';

    private void QueueIncomingFrame(string text, ushort receivedTimeStamp)
    {
        if (text[0] != 't')
        {
            return;
        }

        const int headerLength = 5;
        if (text.Length < headerLength)
        {
            throw new SlcanProtocolException(
                "The CAN adapter returned a truncated standard frame.");
        }
        if (!ushort.TryParse(text.AsSpan(1, 3), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id)
            || id > 0x7ff)
        {
            throw new SlcanProtocolException(
                "The CAN adapter returned an invalid standard CAN ID.");
        }

        var dlcCharacter = text[4];
        if (dlcCharacter < '0' || dlcCharacter > '8')
        {
            throw new SlcanProtocolException(
                "The CAN adapter returned an invalid data length.");
        }

        var dataLength = (dlcCharacter - '0') * 2;
        var payloadEnd = headerLength + dataLength;
        var timestampLength = text.Length - payloadEnd;
        if (timestampLength is not (0 or 4))
        {
            throw new SlcanProtocolException(
                "The CAN adapter returned a standard frame with invalid payload or timestamp length.");
        }

        byte[] data;
        try
        {
            data = Convert.FromHexString(text.AsSpan(headerLength, dataLength));
        }
        catch (FormatException exception)
        {
            throw new SlcanProtocolException(
                $"The CAN adapter returned invalid frame data: {exception.Message}");
        }

        var timestamp = receivedTimeStamp;
        if (timestampLength == 4 && !ushort.TryParse(
            text.AsSpan(payloadEnd, 4),
            NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out timestamp))
        {
            throw new SlcanProtocolException(
                "The CAN adapter returned an invalid timestamp.");
        }
        if (_listenIds.Count > 0 && !_listenIds.Contains(id))
        {
            return;
        }

        var frame = new CanFrame
        {
            TimeStamp = timestamp,
            Id = id,
            Data = data
        };
        LogReceivedFrame(frame);

        lock (_queueSync)
        {
            _queuedFrames.Add(frame);
        }
    }

    private void LogSentFrame(CanFrame frame)
    {
        if (_verbose)
        {
            Log.WriteLine(
                $"Sent frame: ID={frame.Id:X3}, Timestamp={frame.TimeStamp}, Data={BitConverter.ToString(frame.Data)}");
        }
    }

    private void LogReceivedFrame(CanFrame frame)
    {
        if (_verbose)
        {
            Log.WriteLine(
                $"Received frame: ID={frame.Id:X3}, Timestamp={frame.TimeStamp}, Data={BitConverter.ToString(frame.Data)}");
        }
    }

    private ushort GetElapsedChannelTime() =>
        (ushort)(_channelTimer.ElapsedMilliseconds & 0xffff);

    private void FailReader(Exception exception)
    {
        Interlocked.CompareExchange(ref _readerFailure, exception, null);
        _stopReader = true;

        lock (_pendingReplySync)
        {
            if (_pendingReply is not null)
            {
                _pendingReply.Failure = exception;
                _pendingReply.Signal.Set();
            }
        }
    }

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw new InvalidOperationException(
                $"Operation invalid when {nameof(SlCanInterface)} is closed.");
        }
    }

    private void ThrowIfReaderFailed()
    {
        if (Volatile.Read(ref _readerFailure) is { } exception)
        {
            throw new IOException("The CAN background reader failed.", exception);
        }
    }

    private enum ExpectedSerialReply
    {
        Acknowledgement,
        TransmitAcknowledgement
    }

    private sealed record SerialLine(string Text, bool IsBell, ushort ReceivedTimeStamp);

    private sealed class SlcanProtocolException(string message) : Exception(message);

    private sealed class PendingSerialReply(
        string command,
        ExpectedSerialReply expectedReply,
        ManualResetEventSlim signal)
    {
        public string Command { get; } = command;
        public ExpectedSerialReply ExpectedReply { get; } = expectedReply;
        public ManualResetEventSlim Signal { get; } = signal;
        public Exception? Failure { get; set; }
    }

    private readonly Lock _writeSync = new();
    private readonly Lock _queueSync = new();
    private readonly Lock _pendingReplySync = new();
    private readonly List<CanFrame> _queuedFrames = [];
    private readonly TimeSpan _commandTimeout = TimeSpan.FromSeconds(2);
    private readonly Stopwatch _channelTimer = new();
    private PendingSerialReply? _pendingReply;
    private Thread? _readerThread;
    private Exception? _readerFailure;
    private volatile bool _isOpen;
    private volatile bool _stopReader;
    private readonly bool _usesCommandAcknowledgements;
    private bool _closed;

    private readonly IInterface _serialPort;
    private readonly HashSet<ushort> _listenIds;
    private readonly bool _verbose;


    public SlCanInterface(
        IInterface serialPort,
        int serialBaud = 115200,
        int canBitRate = 500000,
        ushort[]? listenIds = null,
        bool verbose = false)
    {
        ArgumentNullException.ThrowIfNull(serialPort);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(serialBaud, 0);

        if (listenIds is not null && listenIds.Any(id => id > 0x7ff))
        {
            throw new ArgumentOutOfRangeException(
                nameof(listenIds), "Standard CAN IDs must be from 0x000 through 0x7FF.");
        }

        _serialPort = serialPort;
        _listenIds = listenIds is null ? [] : [.. listenIds];
        _verbose = verbose;

        _serialPort.SetBaudRate(serialBaud);
        _serialPort.SetParity(Parity.None);
        // _serialPort.DataBits = 8;
        // _serialPort.StopBits = StopBits.One;
        // _serialPort.Handshake = Handshake.None;
        // _serialPort.Encoding = Encoding.ASCII;
        _serialPort.SetDtr(false);
        _serialPort.SetRts(false);
        _serialPort.ReadTimeout = (int)_commandTimeout.TotalMilliseconds;
        _serialPort.WriteTimeout = (int)_commandTimeout.TotalMilliseconds;

        var initialized = false;
        try
        {
            _serialPort.ClearReceiveBuffer();
            // _serialPort.DiscardOutBuffer();

            _usesCommandAcknowledgements = ProbeCommandReplyStyleUnlocked();
            SendInitializationCommandUnlocked(GetBitRateCommand(canBitRate));
            initialized = true;
        }
        finally
        {
            if (!initialized)
            {
                _closed = true;
            }
        }
    }
}
