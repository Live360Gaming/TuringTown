/**
 * The cards this phone has marked, and whether they are locked in. A tap shows at once and the whole selection is sent each
 * time; the server's word is final. Each send takes a ticket, and the newest one the server took is what a refusal falls
 * back to.
 */
export function createPicks() {
    let selected = [];
    let accepted = [];
    let locked = false;
    let sent = 0;
    let taken = 0;
    return {
        get selected() {
            return selected;
        },
        get locked() {
            return locked;
        },
        /** Marks a card, or takes the mark back. Does nothing once locked in. */
        toggle(id) {
            if (locked) return;
            selected = selected.includes(id) ? selected.filter(other => other !== id) : [...selected, id];
        },
        send: () => ++sent,
        /** The server took the cards sent with `ticket`. */
        take(ticket, ids) {
            if (ticket < taken) return;
            taken = ticket;
            accepted = ids;
        },
        /** The newest send was refused: back to what the server has. */
        undo() {
            selected = accepted;
        },
        /** The server locked in what is selected. */
        lock() {
            accepted = selected;
            locked = true;
        },
        /**
         * What the server says after a (re)join, and as the Lineup opens. That first word can come after a quick first tap,
         * so "nothing marked" never clears marks already on their way.
         */
        restore(yours) {
            if (!yours?.choices || (sent > 0 && !yours.choices.length)) return;
            selected = accepted = [...yours.choices];
            locked = !!yours.submitted;
        },
    };
}
