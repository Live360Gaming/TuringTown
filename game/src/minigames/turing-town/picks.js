/**
 * Which card this phone has picked, as far as the server has said. Picks can be sent faster than they are answered: each
 * takes a ticket when it is sent, and an accepted one counts unless a later one was accepted before it. So when a second
 * pick is refused, the first still shows.
 */
export function createPicks(picked = null) {
    let sent = 0;
    let taken = 0;
    return {
        get picked() {
            return picked;
        },
        send: () => ++sent,
        /** The server took the pick sent with `ticket`. */
        take(ticket, id) {
            if (ticket < taken) return;
            taken = ticket;
            picked = id;
        },
        /** What the server says after a (re)join; nothing said changes nothing. */
        restore(id) {
            picked = id ?? picked;
        },
    };
}
