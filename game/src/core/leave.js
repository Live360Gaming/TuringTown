/**
 * Leaves a room for good: tells the server (briefly; a dead connection must not keep the player waiting), closes the
 * session, forgets its seat and goes back to the menu. Pressing Quit twice, or Quit while the connection is coming
 * back, still leaves once: the first call is shared.
 *
 * `deps`: {stopReconnecting(session), invoke(session, method), close(session), clear(session), toMenu(), wait(ms)}.
 * `close` closes only `session` (never a newer one), and `clear` removes its seat only if it is still the saved one.
 */
export function leaveSession(session, deps, {timeoutMs = 1500} = {}) {
    if (session?.leaving) return session.leaving;
    const run = async () => {
        if (session) {
            // First, so nothing reconnects (and takes the seat back) while we leave.
            deps.stopReconnecting(session);
            // The TV quitting closes the room, so the players are told goodbye instead of being left hanging. A player
            // quitting gives up their seat at once (in the lobby the next player takes the lead).
            if (session.joined) {
                const call = session.role === 'host' ? 'CloseRoom' : 'LeaveRoom';
                await Promise.race([deps.invoke(session, call).catch(() => {}), deps.wait(timeoutMs)]);
            }
            deps.close(session);
            deps.clear(session);
        }
        deps.toMenu();
    };
    const leaving = run();
    if (session) session.leaving = leaving;
    return leaving;
}
