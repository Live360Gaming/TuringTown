import {HubConnectionBuilder, HubConnectionState, LogLevel} from '@microsoft/signalr';
import {serverBase} from './network.js';

export {HubConnectionState};

/**
 * Builds (does not start) a connection to the game hub. `on` maps hub event names to handlers, registered before the
 * connection starts so no event is missed; `onclose` is called when it drops. There is no automatic reconnect here:
 * GameSession owns reconnecting (core/reconnect.js), so there is exactly one place that does it.
 */
export function buildGameHub({on = {}, onclose}) {
    const connection = new HubConnectionBuilder()
        .withUrl(`${serverBase()}/hubs/game`)
        .configureLogging(LogLevel.Warning)
        .build();

    for (const [name, handler] of Object.entries(on)) connection.on(name, handler);
    if (onclose) connection.onclose(onclose);
    return connection;
}

/** SignalR wraps server HubException messages in boilerplate; return just the readable part. */
export function hubErrorMessage(err) {
    const msg = err?.message ?? String(err);
    const marker = 'HubException: ';
    const i = msg.lastIndexOf(marker);
    return i >= 0 ? msg.slice(i + marker.length) : msg;
}

/**
 * The server's answers to a join that mean the seat or room is gone for good (anything else, such as no network or a
 * server that is restarting, is worth trying again). The keys are the server's exact messages (Hubs/JoinRefusals.cs);
 * JoinRefusalTests fails when the two lists disagree.
 */
export const FINAL_JOIN_ERRORS = new Map([
    ['Room not found.', 'That game has ended.'],
    ['Invalid player.', 'Your seat in that game is no longer available.'],
    ['Invalid host token.', 'That room has closed.'],
]);
