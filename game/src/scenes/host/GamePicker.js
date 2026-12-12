import {HOST_CENTER_X} from "../../constants.js";
import {createTextButton} from "../../core/ui/Button.js";
import {COLORS, textStyle} from "../../core/theme.js";
import {drawPlate} from "../../core/ui/Plate.js";
import {lineupLine} from "../../core/lineup.js";

// The games panel under the TV lobby's marquee: the night's lineup line, a hint, a row of chips (AI picks, then one per
// game), then the toggles row (the Saboteur and, for a single game, the final reveal).
const PANEL_TOP = 120;
const LINEUP_Y = 150;
const GAMES_LABEL_Y = 190;
const GAMES_ROW_Y = 238;
const REVEAL_ROW_Y = 298;
const CHIP_W = 230;
const CHIP_GAP = 16;
const TOGGLE_W = 340;

// The Saboteur setting (RoomSettings.Saboteur on the server): its chip's words, and what a tap moves it to.
const SABOTEUR_MODES = {
    Off: {label: 'OFF', next: 'On'},
    On: {label: 'ON ✓', next: 'AiDecides'},
    AiDecides: {label: 'AI DECIDES ✓', next: 'Off'},
};

/**
 * The games panel. Tapping a game adds it to the order (its number shows on the chip) or takes it out; "AI picks"
 * clears the order. Under them, the Saboteur setting (off, on, or the AI decides) and, with exactly one game picked, a
 * toggle choosing whether the final reveal (every role, Humans vs AI) follows it. The server decides: a tap only calls
 * `onChange(settingsChange)`, and `draw(state)` redraws from the server's state.
 */
export class GamePicker {
    constructor(scene, {onChange}) {
        this.scene = scene;
        this.onChange = onChange;
        this.chips = [];
        this.state = null;
        // One plate behind the lineup line, the hint and the chips (sized in draw).
        this.panel = scene.add.graphics();
        // What tonight is: the games (the AI's pick or the host's), and the side with more points at the end wins.
        this.lineupText = scene.add.text(HOST_CENTER_X, LINEUP_Y, '',
            textStyle('instruction', {fontSize: '24px', color: COLORS.cyan, align: 'center', wordWrap: {width: 1000, useAdvancedWrap: true}})).setOrigin(0.5);
        scene.add.text(HOST_CENTER_X, GAMES_LABEL_Y, 'Tap the games in the order to play them, or let the AI pick',
            textStyle('name', {fontSize: '20px', color: COLORS.textMuted})).setOrigin(0.5);
    }

    /** Redraws the panel for the room's state. Returns the panel's bottom edge. */
    draw(state) {
        const scene = this.scene;
        this.state = state;
        this.chips.forEach(chip => chip.destroy());
        this.chips = [];
        const {availableGames = [], settings = {}, phase} = state;
        const picked = settings.games ?? [];
        const open = phase === 'Lobby';
        // One line: a long lineup shrinks to fit the panel instead of wrapping into the hint under it.
        this.lineupText.setText(`GAME NIGHT: HUMANS VS AI. ${lineupLine(state)}`).setFontSize(24);
        for (let size = 24; this.lineupText.height > size * 1.6 && size > 16; ) this.lineupText.setFontSize(size -= 1);

        const chips = [{id: null, title: 'AI picks'}, ...availableGames];
        const rowW = chips.length * CHIP_W + (chips.length - 1) * CHIP_GAP;
        chips.forEach((game, i) => {
            const order = game.id === null ? -1 : picked.indexOf(game.id);
            const on = game.id === null ? picked.length === 0 : order >= 0;
            const label = order >= 0 ? `${order + 1}. ${game.title}` : game.title;
            const x = HOST_CENTER_X - rowW / 2 + CHIP_W / 2 + i * (CHIP_W + CHIP_GAP);
            // Picked chips are solid green with their number; the rest are dark with a cyan edge.
            const chip = createTextButton(scene, x, GAMES_ROW_Y, on ? `✓ ${label}` : label, () => this.pick(game.id),
                {width: CHIP_W, height: 56, fontSize: '22px', variant: on ? 'on' : 'chip'});
            chip.setEnabled(open);
            this.chips.push(chip);
        });

        // The toggles row: the Saboteur always, the final reveal beside it for a single game.
        const single = picked.length === 1;
        const saboteur = SABOTEUR_MODES[settings.saboteur] ? settings.saboteur : 'Off';
        const toggle = createTextButton(scene, single ? HOST_CENTER_X - TOGGLE_W / 2 - CHIP_GAP / 2 : HOST_CENTER_X, REVEAL_ROW_Y,
            `Saboteur: ${SABOTEUR_MODES[saboteur].label}`, () => this.onChange({saboteur: SABOTEUR_MODES[saboteur].next}),
            {width: TOGGLE_W, height: 50, fontSize: '20px', variant: saboteur === 'Off' ? 'chip' : 'on'});
        toggle.setEnabled(open);
        this.chips.push(toggle);

        if (single) {
            const reveal = createTextButton(scene, HOST_CENTER_X + TOGGLE_W / 2 + CHIP_GAP / 2, REVEAL_ROW_Y,
                `Final reveal: ${settings.finalReveal ? 'ON ✓' : 'OFF'}`, () => this.onChange({finalReveal: !settings.finalReveal}),
                {width: TOGGLE_W, height: 50, fontSize: '20px', variant: settings.finalReveal ? 'on' : 'chip'});
            reveal.setEnabled(open);
            this.chips.push(reveal);
        }

        const panelW = Math.max(rowW, 1000) + 48;
        const panelBottom = REVEAL_ROW_Y + 25 + 16;
        drawPlate(this.panel, HOST_CENTER_X - panelW / 2, PANEL_TOP, panelW, panelBottom - PANEL_TOP);
        return panelBottom;
    }

    /** "AI picks" (id null) clears the order; a game is added to the end of the order, or taken out if it is in it. */
    pick(id) {
        const picked = this.state?.settings?.games ?? [];
        const games = id === null ? [] : picked.includes(id) ? picked.filter(g => g !== id) : [...picked, id];
        this.onChange({games});
    }
}
