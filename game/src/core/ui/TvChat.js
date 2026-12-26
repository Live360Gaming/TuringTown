import {ChatFeed} from './ChatFeed.js';
import {drawPlate} from './Plate.js';
import {COLORS, textStyle} from '../theme.js';

/**
 * The room's chat on the TV, in the box {x, y, w, h}: the latest lines (bots and humans alike, by alias), who is
 * typing, and a soft pop for each new line. `hint` shows until someone speaks. Returns null when the box is too small to be readable.
 * `shows(message)` picks which lines belong here (all of them by default).
 */
export function createTvChat(scene, {x, y, w, h}, hint, {shows = () => true} = {}) {
    if (h < 80) return null;
    const session = scene.session;
    drawPlate(scene.add.graphics(), x, y, w, h, {alpha: 0.82, edgeAlpha: 0.4, radius: 16});
    const feed = new ChatFeed(scene, {x: x + 16, y: y + 10, width: w - 36, height: h - 20, fontSize: 20, avatarSize: 34});

    // Until someone speaks, the box says what it is for.
    const empty = scene.add.text(x + w / 2, y + h / 2, hint,
        textStyle('body', {fontSize: '20px', color: COLORS.textMuted})).setOrigin(0.5);
    const show = transcript => {
        const messages = transcript.filter(shows);
        feed.setMessages(messages);
        empty.setVisible(messages.length === 0);
    };
    show(session.transcript);

    scene.listen(session, 'transcript', show);
    scene.listen(session, 'chat', message => {
        if (!shows(message)) return;
        feed.add(message);
        empty.setVisible(false);
        scene.playSound('message_sfx2');
    });
    const showTyping = typing => feed.setTyping(session.roster.filter(p => typing.has(p.id)).map(p => p.alias));
    scene.listen(session, 'typing', showTyping);
    showTyping(new Set(session.typing.keys()));
    scene.events.once('shutdown', () => feed.destroy());
    return feed;
}
