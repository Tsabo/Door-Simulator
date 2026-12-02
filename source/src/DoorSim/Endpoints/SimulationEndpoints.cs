using DoorSim.Validation;

namespace DoorSim.Endpoints;

public static class SimulationEndpoints
{
    public static IEndpointRouteBuilder MapSimulationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/simulate").WithTags("Simulation");

        // Library-backed events (card looked up by ID)
        group.MapPost("/event", async (DoorEventRequest request, SimulationOrchestrator orchestrator, IReaderBank bank, CardLibraryService cardService, CardFormatService formatService) =>
            {
                var validationError = SimulationValidation.Validate(request);

                if (validationError is not null)
                    return Results.BadRequest(validationError);

                if (MissingReader(bank, request.ReaderId) is { } missing)
                    return missing;

                if (request.EventType != DoorEventType.EgressCycle)
                {
                    var card = await cardService.GetAsync(request.CardEntryId!.Value);

                    if (card is null)
                        return Results.NotFound($"Card {request.CardEntryId.Value} not found in library.");

                    if (card.Format == WiegandFormat.Custom)
                    {
                        var format = await formatService.GetAsync(card.CustomFormatId!.Value);

                        if (format is null)
                            return Results.NotFound($"Custom format {card.CustomFormatId} not found.");

                        var boundsError = CardFormatValidation.ValidateCredential(card.CardNumber, card.FacilityCode, format);

                        if (boundsError is not null)
                            return Results.BadRequest(boundsError);
                    }
                }

                await orchestrator.RunEventAsync(request);

                return Results.Ok();
            })
            .WithName("RunEvent")
            .WithSummary("Simulate a card-read or door event using a card from the library.")
            .WithDescription(
                "Looks up the card by CardEntryId (required unless EventType is EgressCycle) and behaves " +
                "according to EventType: CardReadOnly sends just a card read; AccessCycle sends a card read " +
                "followed by a door open/close cycle using the configured timing settings; EgressCycle ignores " +
                "the card entirely and simulates a REX-triggered egress cycle. Use /raw-event for the same " +
                "EventType-driven behavior with a raw card value instead of a saved library card.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status400BadRequest)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        // Raw value send (no library entry needed)
        group.MapPost("/send-card", async (RawCardRequest request, SimulationOrchestrator orchestrator, IReaderBank bank, CardFormatService formatService) =>
            {
                var validationError = SimulationValidation.Validate(request);

                if (validationError is not null)
                    return Results.BadRequest(validationError);

                if (MissingReader(bank, request.ReaderId) is { } missing)
                    return missing;

                if (request.Format == WiegandFormat.Custom)
                {
                    var format = await formatService.GetAsync(request.CustomFormatId!.Value);

                    if (format is null)
                        return Results.NotFound($"Custom format {request.CustomFormatId} not found.");

                    var boundsError = CardFormatValidation.ValidateCredential(request.CardNumber, request.FacilityCode, format);

                    if (boundsError is not null)
                        return Results.BadRequest(boundsError);
                }

                await orchestrator.SendCardAsync(request);

                return Results.Ok();
            })
            .WithName("SendRawCard")
            .WithSummary("Send a single raw card read — no library entry, no door/REX cycle.")
            .WithDescription(
                "Always behaves like /event's CardReadOnly case, but takes an inline CardNumber/FacilityCode/" +
                "Format instead of a CardEntryId — use it to test a card value that hasn't been saved to the " +
                "card library. It never opens the door or trips REX; for that, use /raw-event with " +
                "EventType = AccessCycle or EgressCycle.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status400BadRequest)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        // Raw bit-stream send (no library entry or format calculation needed)
        group.MapPost("/send-bits", async (RawBitsRequest request, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                var validationError = SimulationValidation.Validate(request);

                if (validationError is not null)
                    return Results.BadRequest(validationError);

                if (MissingReader(bank, request.ReaderId) is { } missing)
                    return missing;

                await orchestrator.SendBitsAsync(request);

                return Results.Ok();
            })
            .WithName("SendRawBits")
            .WithSummary("Send a raw bit-stream card read — literal bits without format calculation or parity wrapping.")
            .WithDescription(
                "Transmits an arbitrary binary bit string (e.g. \"10000000000010100011100100\") to the reader " +
                "without requiring facility code, card number, or standard format rules. For Wiegand, bits are pulsed " +
                "across D0/D1 in left-to-right order. For OSDP, bits are queued as an osdp_RAW reply.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status400BadRequest)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        group.MapPost("/keypad", async (KeypadRequest request, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                var validationError = SimulationValidation.Validate(request);

                if (validationError is not null)
                    return Results.BadRequest(validationError);

                if (MissingReader(bank, request.ReaderId) is { } missing)
                    return missing;

                var doorError = KeypadEncoding.ValidateFor(bank.GetReader(request.ReaderId).Config, request.Keys);

                if (doorError is not null)
                    return Results.BadRequest(doorError);

                await orchestrator.SendKeypadAsync(request);

                return Results.Ok();
            })
            .WithName("SendKeypad")
            .WithSummary("Send keypad presses (0-9, * and #) from a reader with a keypad.")
            .WithDescription(
                "The door must have 'Has keypad' enabled. For OSDP, the keys are queued as a single osdp_KEYPAD " +
                "reply (* is reported as 0x7F, # as 0x0D). For Wiegand, the door's keypad mode decides the framing: " +
                "FourBit and EightBit send one burst per key; Pin26 buffers digits until '#' (with '*' clearing the " +
                "buffer) and sends each PIN as the card number of a 26-bit frame with the configured facility code, " +
                "so in Pin26 mode the keys must end with '#'.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status400BadRequest)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        group.MapPost("/raw-event", async (RawDoorEventRequest request, SimulationOrchestrator orchestrator, IReaderBank bank, CardFormatService formatService) =>
            {
                var validationError = SimulationValidation.Validate(request);

                if (validationError is not null)
                    return Results.BadRequest(validationError);

                if (MissingReader(bank, request.ReaderId) is { } missing)
                    return missing;

                if (request.EventType != DoorEventType.EgressCycle && request.Format == WiegandFormat.Custom)
                {
                    var format = await formatService.GetAsync(request.CustomFormatId!.Value);

                    if (format is null)
                        return Results.NotFound($"Custom format {request.CustomFormatId} not found.");

                    var boundsError = CardFormatValidation.ValidateCredential(request.CardNumber, request.FacilityCode, format);

                    if (boundsError is not null)
                        return Results.BadRequest(boundsError);
                }

                await orchestrator.RunRawEventAsync(request);

                return Results.Ok();
            })
            .WithName("RunRawEvent")
            .WithSummary("Simulate a card-read or door event using a raw card value instead of a library entry.")
            .WithDescription(
                "The general-purpose version of /send-card: same EventType-driven behavior as /event " +
                "(CardReadOnly / AccessCycle / EgressCycle), but takes CardNumber/FacilityCode/Format directly " +
                "instead of looking up a CardEntryId. Use /send-card as a shorthand when you only need " +
                "EventType = CardReadOnly.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status400BadRequest)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        // Direct DPS / REX primitives (no status tracking, instant)
        group.MapPost("/door/{readerId:int}/open", async (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                await orchestrator.OpenDoorAsync(readerId);

                return Results.Ok();
            })
            .WithName("OpenDoor")
            .WithSummary("Force the door position switch (DPS) to the open state.")
            .WithDescription("Direct hardware primitive — takes effect immediately, bypassing the status " +
                             "tracking and timing that /event and /raw-event use.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        group.MapPost("/door/{readerId:int}/close", async (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                await orchestrator.CloseDoorAsync(readerId);

                return Results.Ok();
            })
            .WithName("CloseDoor")
            .WithSummary("Force the door position switch (DPS) to the closed state.")
            .WithDescription("Direct hardware primitive — takes effect immediately, no status tracking.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        group.MapPost("/rex/{readerId:int}/quick", async (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                await orchestrator.QuickRexAsync(readerId);

                return Results.Ok();
            })
            .WithName("QuickRex")
            .WithSummary("Trip request-to-exit (REX), hold for the configured QuickRexMs, then reset.")
            .WithDescription("Direct hardware primitive — no status tracking. Does not open the door itself; " +
                             "a panel watching REX is expected to react to it.")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        // Reader status polling
        group.MapGet("/status/{readerId:int}", (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                return Results.Ok(orchestrator.GetStatus(readerId));
            })
            .WithName("GetReaderStatus")
            .WithSummary("Get a reader's current simulation status.")
            .WithDescription("One of Idle, Running, Success, or Error — reflects the most recent /event, " +
                             "/send-card, or /raw-event call for this reader.")
            .Produces<SimulationStatus>()
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        // OSDP connectivity (always true for Wiegand)
        group.MapGet("/connectivity/{readerId:int}", (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                return Results.Ok(orchestrator.GetConnectivity(readerId));
            })
            .WithName("GetReaderConnectivity")
            .WithSummary("Get whether the reader's transport is currently connected.")
            .WithDescription("Always true for Wiegand readers (no handshake). For OSDP readers, reflects " +
                             "whether the panel has polled within the connection timeout window.")
            .Produces<bool>()
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        // SSE stream — pushes DoorStatusUpdate[] for all active doors every 500 ms.
        // Replaces per-reader polling; a single persistent connection covers all doors.
        group.MapGet("/stream", (SimulationOrchestrator orchestrator, CancellationToken ct) =>
                TypedResults.ServerSentEvents(orchestrator.StreamStatusAsync(ct: ct)))
            .WithName("StreamStatus")
            .WithSummary("Server-Sent Events stream of every active door's status.")
            .WithDescription("Pushes a DoorStatusUpdate[] covering all active doors roughly every 500ms over a " +
                             "single persistent connection — use this instead of polling /status and /connectivity per " +
                             "reader.");

        // Queue inspection and management
        group.MapGet("/queue/{readerId:int}", (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                return Results.Ok(orchestrator.GetQueue(readerId));
            })
            .WithName("GetReaderQueue")
            .WithSummary("Get the list of active and pending simulation items in a reader's queue.")
            .Produces<SimulationQueueItemDto[]>()
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        group.MapDelete("/queue/{readerId:int}", (int readerId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                orchestrator.ClearQueue(readerId);

                return Results.NoContent();
            })
            .WithName("ClearReaderQueue")
            .WithSummary("Clear all pending items from a reader's simulation queue.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        group.MapDelete("/queue/{readerId:int}/{itemId:guid}", (int readerId, Guid itemId, SimulationOrchestrator orchestrator, IReaderBank bank) =>
            {
                if (MissingReader(bank, readerId) is { } missing)
                    return missing;

                var cancelled = orchestrator.CancelQueueItem(readerId, itemId);

                return cancelled
                    ? Results.NoContent()
                    : Results.NotFound($"Queue item {itemId} not found for reader {readerId}.");
            })
            .WithName("CancelReaderQueueItem")
            .WithSummary("Cancel a specific simulation item in a reader's queue.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<string>(StatusCodes.Status404NotFound)
            .Produces<string>(StatusCodes.Status409Conflict);

        return app;
    }

    /// <summary>
    /// 404 when the reader is unknown; 409 when the door exists but cannot run on this host
    /// (e.g. a Wiegand door without GPIO); null when the reader is active.
    /// </summary>
    private static IResult? MissingReader(IReaderBank bank, int readerId)
    {
        if (bank.ContainsReader(readerId))
            return null;

        return bank.GetUnavailableReason(readerId) is { } reason
            ? Results.Conflict(reason)
            : Results.NotFound($"Reader {readerId} not found in the active bank.");
    }
}
