import {currentSeason} from '../season.js';
import {FONTS, textResolution} from '../theme.js';

// The main menu's two big buttons (TV and JOIN). The painted art gives the metal frame, the glowing icon and any
// seasonal decorations; the words are real text drawn on a "screen" set into the art, so they stay sharp and are sized
// for the screen they are on (the art's own lettering is too small on a phone, and is covered by the screen).

/**
 * Where each piece of art has its lettering, as fractions of the image: {x, y, w, h} of the area the screen covers,
 * and the screen's fill. Keyed by season, then texture key. Art not listed here uses the default season's numbers.
 */
const TEXT_AREAS = {
    default: {
        start_tv_btn: {x: 0.365, y: 0.22, w: 0.55, h: 0.62, fill: 0x06240f},
        join_phone_btn: {x: 0.325, y: 0.22, w: 0.585, h: 0.6, fill: 0x170c03},
    },
    christmas: {
        start_tv_btn: {x: 0.385, y: 0.28, w: 0.445, h: 0.51, fill: 0x041a0b},
        join_phone_btn: {x: 0.315, y: 0.27, w: 0.525, h: 0.49, fill: 0x150b03},
    },
};

/** The smallest subtitle, in CSS px: readable on a 320px phone. */
const MIN_SUBTITLE = 14;

/**
 * A menu button: the art `key`, with `title` and `subtitle` as live text on a screen glowing in `accent` (a number,
 * e.g. 0x39ff14). `short` is the subtitle for a button too small for all of it. `resize(width)` sizes the whole button to `width` px; position it with setPosition. Hover and press
 * scale it a little, and `onClick` runs on release.
 */
export function createMenuButton(scene, key, {title, subtitle, short = subtitle, accent}, onClick) {
    const art = scene.add.image(0, 0, key);
    const screen = scene.add.graphics();
    const dpr = textResolution();
    const glow = `#${accent.toString(16).padStart(6, '0')}`;
    const titleText = scene.add.text(0, 0, title, {fontFamily: FONTS.display, color: '#ffffff'})
        .setOrigin(0.5).setResolution(dpr).setShadow(0, 0, glow, 14, false, true);
    const subtitleText = scene.add.text(0, 0, subtitle, {fontFamily: FONTS.ui, fontStyle: '800', color: '#ffffff', align: 'center'})
        .setOrigin(0.5).setResolution(dpr).setShadow(0, 0, glow, 6, false, true);
    const button = scene.add.container(0, 0, [art, screen, titleText, subtitleText]);
    const area = TEXT_AREAS[currentSeason()]?.[key] ?? TEXT_AREAS.default[key];

    button.resize = (width) => {
        const scale = width / art.width;
        art.setScale(scale);
        const w = art.displayWidth, h = art.displayHeight;
        const box = {x: -w / 2 + area.x * w, y: -h / 2 + area.y * h, w: area.w * w, h: area.h * h};
        const radius = Math.min(14, box.h * 0.18);
        screen.clear()
            .fillStyle(area.fill, 1).fillRoundedRect(box.x, box.y, box.w, box.h, radius)
            .lineStyle(Math.max(1.5, box.h * 0.03), accent, 0.75).strokeRoundedRect(box.x, box.y, box.w, box.h, radius);

        // The title first, then the subtitle in what is left: the full words if they fit in two readable lines,
        // else the short form (the same words, minus the lead-in); the title gives way only as a last resort.
        const inner = box.w * 0.88;
        let size = Math.round(box.h * 0.42);
        titleText.setFontSize(size);
        while (titleText.width > inner && size > 12) titleText.setFontSize(--size);
        // One line if it fits; on two lines the break goes before the bracket ("START HOST CLIENT / (TV SCREEN)").
        const fits = (words, anyBreak = false) => {
            const forms = [words, words.replace(' (', '\n(')];
            for (let sub = Math.max(MIN_SUBTITLE, Math.round(box.h * 0.2)); sub >= MIN_SUBTITLE; sub--) {
                subtitleText.setFontSize(sub);
                for (const form of forms) {
                    subtitleText.setText(form).setWordWrapWidth(inner, true);
                    const lines = subtitleText.getWrappedText().length;
                    // Only forms that wrap where intended: one line, or exactly the break before the bracket.
                    if ((anyBreak || lines === form.split('\n').length) && lines <= 2 && titleText.height + subtitleText.height <= box.h * 0.92) return true;
                }
            }
            return false;
        };
        if (!fits(subtitle) && !fits(short, true)) {
            while (titleText.height + subtitleText.height > box.h * 0.92 && size > 12) titleText.setFontSize(--size);
        }

        const gap = box.h * 0.04;
        const total = titleText.height + gap + subtitleText.height;
        const top = box.y + (box.h - total) / 2;
        titleText.setPosition(box.x + box.w / 2, top + titleText.height / 2);
        subtitleText.setPosition(box.x + box.w / 2, top + titleText.height + gap + subtitleText.height / 2);
        button.setSize(w, h);
        return button;
    };

    // The art is the hit area; the button grows on hover, shrinks while pressed, and acts on release.
    art.setInteractive({useHandCursor: true});
    art.on('pointerover', () => button.setScale(1.05));
    art.on('pointerout', () => button.setScale(1));
    art.on('pointerdown', () => button.setScale(0.96));
    art.on('pointerup', () => {
        button.setScale(1.05);
        onClick();
    });

    return button;
}
