using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class Icom7100CwKeyerTests
{
    [Theory]
    [InlineData("nak")]
    [InlineData("bad-bcd")]
    [InlineData("timeout")]
    [InlineData("no-rf")]
    [InlineData("stop")]
    public async Task OptionalMeterNeverReplaysCwOrReplacesRxCheck(string scenario)
    {
        CivFrame[] meterResponses = scenario switch
        {
            "nak" => [new(0xE0, 0x88, 0xFA)],
            "bad-bcd" => [new(0xE0, 0x88, 0x15, [0x11, 0, 0xFF])],
            "no-rf" => [new(0xE0, 0x88, 0x15, [0x11, 0, 0])],
            _ => []
        };
        bool stop = scenario == "stop";
        FakeCivTransport transport = new(
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x03, 0x01, 0x01, 255, 25),
            new CivFrame(0xE0, 0x88, 0xFA),
            Ack(), TransceiverStatus(true),
            .. meterResponses,
            stop ? Ack() : TransceiverStatus(false),
            stop ? TransceiverStatus(false) : Ack(),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
        ])
        { MeterBehavior = scenario };
        List<Icom7100TxReading> readings = [];
        await using Icom7100CwKeyer keyer = new(transport, TimeProvider.System, false, false,
            meterUpdated: readings.Add);
        Task sending = keyer.SendAsync(MorseKeyingEncoder.Encode("E", 48));
        if (stop)
        {
            await transport.MeterStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await keyer.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        }
        else
        {
            await sending;
            Icom7100TxReading reading = Assert.Single(readings);
            Assert.Equal(Icom7100SplitMode.Unknown, reading.SplitMode);
            Assert.Equal(scenario == "no-rf" ? 0 : (int?)null, reading.PeakPo);
            Assert.Null(reading.PeakSwr);
        }
        Assert.True(keyer.LastReceiveConfirmed);
        Assert.True(keyer.LastRestoreSucceeded);
        Assert.Single(transport.Requests, frame => frame.Command == 0x17 && frame.Data.Span[0] != 0xFF);
        Assert.Single(transport.Requests, frame => frame.Command == 0x15);
    }

    [Fact]
    public async Task SendsCwAndRestoresEveryChangedSetting()
    {
        int transmissionStarted = 0;
        FakeCivTransport transport = new(
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x03, 0x01, 0x01, 255, 25),
            Ack(), TransceiverStatus(isTransmitting: true), TransceiverStatus(isTransmitting: false),
            Ack(), Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
        ]);
        await using Icom7100CwKeyer keyer = new(
            transport,
            TimeProvider.System,
            transportIsAlreadyOpen: false,
            leaveTransportOpen: false,
            transmissionStarted: () => transmissionStarted++);
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode("E", 48);

        await keyer.SendAsync(plan);

        Assert.True(transport.WasOpened);
        Assert.True(keyer.LastTransmitObserved);
        Assert.True(keyer.LastReceiveConfirmed);
        Assert.Equal(1, transmissionStarted);
        Assert.Equal(25, transport.Requests.Count);
        Assert.Equal([0xFF], transport.Requests[16].Data.ToArray());
        Assert.Equal([0x0C, 0x01, 0x28], transport.Requests[17].Data.ToArray());
        Assert.Equal([0x47, 0x00], transport.Requests[18].Data.ToArray());
        Assert.Equal([0x01, 0x02], transport.Requests[19].Data.ToArray());
    }

    [Fact]
    public async Task TestSendUsesLowPowerAndRestoresFrequencyAndPower()
    {
        FakeCivTransport transport = new(
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(), Ack(), Ack(),
            .. StateResponses(14_060_000, 0x03, 0x01, 0x01, 255, 13),
            Ack(), TransceiverStatus(isTransmitting: true), TransceiverStatus(isTransmitting: false),
            Ack(), Ack(), Ack(), Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
        ]);
        await using Icom7100CwKeyer keyer = new(transport, TimeProvider.System);
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode("E", 48);

        await keyer.SendTestAsync(
            plan,
            new Icom7100CwTestOptions(new RadioFrequency(14_060_000)));

        Assert.True(keyer.LastTransmitObserved);
        Assert.True(keyer.LastReceiveConfirmed);
        Assert.Equal(29, transport.Requests.Count);
        Assert.Equal(0x05, transport.Requests[5].Command);
        Assert.Equal([0x0A, 0x00, 0x13], transport.Requests[6].Data.ToArray());
        Assert.Equal([0xFF], transport.Requests[18].Data.ToArray());
        Assert.Equal([0x0A, 0x00, 0x25], transport.Requests[22].Data.ToArray());
        Assert.Equal(0x05, transport.Requests[23].Command);
    }

    [Fact]
    public async Task ContinuesRestorationWhenStopIsRejected()
    {
        FakeCivTransport transport = new(
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x03, 0x01, 0x01, 255, 25),
            Ack(), TransceiverStatus(isTransmitting: true), TransceiverStatus(isTransmitting: false),
            new CivFrame(0xE0, 0x88, 0xFA),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
        ]);
        await using Icom7100CwKeyer keyer = new(transport, TimeProvider.System);
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode("E", 48);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            keyer.SendAsync(plan));

        Assert.Contains("restoration failed", exception.Message, StringComparison.Ordinal);
        Assert.Equal(25, transport.Requests.Count);
        Assert.NotNull(keyer.LastRestoredState);
        Assert.False(keyer.LastRestoreSucceeded);
    }

    [Fact]
    public async Task RejectsMessageBeforeOpeningHardware()
    {
        FakeCivTransport transport = new([]);
        await using Icom7100CwKeyer keyer = new(transport, TimeProvider.System);
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode(new string('E', 31), 20);

        await Assert.ThrowsAsync<ArgumentException>(() => keyer.SendAsync(plan));

        Assert.False(transport.WasOpened);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task SharedOpenTransportIsNeitherOpenedNorDisposedByKeyer()
    {
        FakeCivTransport transport = new(
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x03, 0x01, 0x01, 255, 25),
            Ack(), TransceiverStatus(isTransmitting: true), TransceiverStatus(isTransmitting: false),
            Ack(), Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
        ]);
        await using (Icom7100CwKeyer keyer = new(
            transport,
            TimeProvider.System,
            transportIsAlreadyOpen: true,
            leaveTransportOpen: true))
        {
            await keyer.SendAsync(MorseKeyingEncoder.Encode("E", 48));
        }

        Assert.False(transport.WasOpened);
        Assert.False(transport.WasDisposed);
    }

    [Fact]
    public async Task SplitsLongConfirmedTextIntoOfficialThirtyCharacterBuffers()
    {
        FakeCivTransport transport = new(
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x03, 0x01, 0x01, 255, 25),
            Ack(), TransceiverStatus(isTransmitting: true), TransceiverStatus(isTransmitting: false),
            Ack(), TransceiverStatus(isTransmitting: true), TransceiverStatus(isTransmitting: false),
            Ack(), Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
        ]);
        await using Icom7100CwKeyer keyer = new(transport, TimeProvider.System);
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode(
            "CQ XX0TEST CQ XX0TEST CQ XX0TEST",
            48);

        await keyer.SendAsync(plan);

        string[] sentParts = transport.Requests
            .Where(static request => request.Command == 0x17 &&
                (request.Data.Length != 1 || request.Data.Span[0] != 0xFF))
            .Select(static request => System.Text.Encoding.ASCII.GetString(request.Data.Span))
            .ToArray();
        Assert.Equal(2, sentParts.Length);
        Assert.Equal(2, keyer.LastMessagePartCount);
        Assert.All(sentParts, static part => Assert.InRange(part.Length, 1, 30));
        Assert.Equal(plan.Text, string.Join(' ', sentParts));
        Assert.True(keyer.LastTransmitObserved);
        Assert.True(keyer.LastReceiveConfirmed);
    }

    [Fact]
    public async Task HumanizedPlanSendsEverySegmentAndAppliesItsSpeed()
    {
        MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
            "CQ CQ DE XX0TEST K",
            48,
            humanizedTiming: true,
            timingSeed: 7421);
        List<CivFrame> responses =
        [
            .. StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
            Ack(), Ack(), Ack(),
            .. StateResponses(14_174_000, 0x03, 0x01, 0x01, 255, 25)
        ];
        int configuredWpm = plan.WordsPerMinute;
        foreach (CwTransmissionSegment segment in plan.EffectiveSegments)
        {
            if (segment.WordsPerMinute != configuredWpm)
            {
                responses.Add(Ack());
                configuredWpm = segment.WordsPerMinute;
            }

            responses.Add(Ack());
            responses.Add(TransceiverStatus(isTransmitting: true));
            responses.Add(TransceiverStatus(isTransmitting: false));
        }

        responses.AddRange([Ack(), Ack(), Ack(), Ack()]);
        responses.AddRange(StateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25));
        FakeCivTransport transport = new(responses);
        await using Icom7100CwKeyer keyer = new(transport, TimeProvider.System);

        await keyer.SendAsync(plan);

        string[] sentParts = transport.Requests
            .Where(static request => request.Command == 0x17 &&
                (request.Data.Length != 1 || request.Data.Span[0] != 0xFF))
            .Select(static request => System.Text.Encoding.ASCII.GetString(request.Data.Span))
            .ToArray();
        Assert.Equal(plan.EffectiveSegments.Select(static segment => segment.Text), sentParts);
        Assert.Equal(plan.EffectiveSegments.Count, keyer.LastMessagePartCount);
        Assert.True(keyer.LastRestoreSucceeded);
    }

    private static CivFrame Ack() => new(0xE0, 0x88, 0xFB);

    private static CivFrame TransceiverStatus(bool isTransmitting) =>
        new(0xE0, 0x88, 0x1C, [0x00, isTransmitting ? (byte)0x01 : (byte)0x00]);

    private static CivFrame FrequencyResponse(long frequency)
    {
        CivFrame request = Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(frequency));
        return new CivFrame(0xE0, 0x88, 0x03, request.Data.Span);
    }

    private static CivFrame[] StateResponses(
        long frequency,
        byte mode,
        byte filter,
        byte breakIn,
        int keySpeed,
        int rfPower) =>
    [
        FrequencyResponse(frequency),
        new CivFrame(0xE0, 0x88, 0x04, [mode, filter]),
        new CivFrame(0xE0, 0x88, 0x16, [0x47, breakIn]),
        LevelResponse(0x0C, keySpeed),
        LevelResponse(0x0A, rfPower)
    ];

    private static CivFrame LevelResponse(byte subcommand, int level) =>
        new(
            0xE0,
            0x88,
            0x14,
            [subcommand, (byte)(level / 100), (byte)((((level % 100) / 10) << 4) | (level % 10))]);

    private sealed class FakeCivTransport(IReadOnlyList<CivFrame> responses) : ICivTransport
    {
        private readonly Queue<CivFrame> _responses = new(responses);

        public string? MeterBehavior { get; init; }
        public TaskCompletionSource MeterStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool WasOpened { get; private set; }

        public bool WasDisposed { get; private set; }

        public List<CivFrame> Requests { get; } = [];

        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            WasOpened = true;
            return ValueTask.CompletedTask;
        }

        public Task<CivFrame> ExchangeAsync(
            CivFrame request,
            Func<CivFrame, bool> responsePredicate,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            if (request.Command == 0x15 && MeterBehavior == "timeout") throw new TimeoutException();
            if (request.Command == 0x15 && MeterBehavior == "stop")
            {
                MeterStarted.TrySetResult();
                return new TaskCompletionSource<CivFrame>().Task.WaitAsync(cancellationToken);
            }
            CivFrame response = _responses.Dequeue();
            Assert.True(responsePredicate(response));
            return Task.FromResult(response);
        }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
