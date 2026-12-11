import {ChatFeed} from '../../../../core/ui/ChatFeed.js';
import {drawPlate} from '../../../../core/ui/Plate.js';
import {COLORS, textStyle} from '../../../../core/theme.js';

/**
 * The room's chat on the TV, in the box {x, y, w, h}: the latest lines (bots and humans alike, by alias), who is
 * typing, and a soft pop for each new line. Returns null when the box is too small to be readable.
 */
export function createTvChat(scene, {x, y, w, h}) {
    if (h < 80) return null;
    const session = scene.session;
    drawPlate(scene.add.graphics(), x, y, w, h, {alpha: 0.82, edgeAlpha: 0.4, radius: 16});
    const feed = new ChatFeed(scene, {x: x + 16, y: y + 10, width: w - 36, height: h - 20, fontSize: 20, avatarSize: 34});

    // Until someone speaks, the box says what it is for.
    const empty = scene.add.text(x + w / 2, y + h / 2, 'Chat from your phone once your answers are in!',
        textStyle('body', {fontSize: '20px', color: COLORS.textMuted})).setOrigin(0.5);
    const show = messages => {
        feed.setMessages(messages);
        empty.setVisible(messages.length === 0);
    };
    show(session.transcript);

    scene.listen(session, 'transcript', show);
    scene.listen(session, 'chat', message => {
        feed.add(message);
        empty.setVisible(false);
        scene.sound.play('message_sfx2');
    });
    const showTyping = typing => feed.setTyping(session.roster.filter(p => typing.has(p.id)).map(p => p.alias));
    scene.listen(session, 'typing', showTyping);
    showTyping(new Set(session.typing.keys()));
    scene.events.once('shutdown', () => feed.destroy());
    return feed;
}
