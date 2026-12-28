import {HOST_CENTER_X} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';
import {CUES} from '../../data/cues.js';
import {COLORS, HEX, textStyle} from '../../../../core/theme.js';

const EDGES = [HEX.cyan, HEX.pink, HEX.gold, HEX.green];

// The category vote: the choices on the TV, the votes coming in.
export class ShoutOutHostCategories extends HostStage {
    constructor() {
        super('ShoutOutHostCategories');
    }

    build() {
        const {categories = [], maxPicks = 2} = this.session.state.data ?? {};
        this.setTitle('Pick your categories');
        if (maxPicks === 2) this.teach(CUES.pick);
        else this.setInstruction(`Choose up to ${maxPicks} on your phone`);

        const w = 360, h = 110, gapX = 30, gapY = 30, cols = 3;
        const rows = Math.ceil(categories.length / cols);
        categories.forEach((category, i) => {
            const row = Math.floor(i / cols);
            const inRow = Math.min(cols, categories.length - row * cols);
            const x = HOST_CENTER_X + ((i % cols) - (inRow - 1) / 2) * (w + gapX);
            const y = this.headerBottom + 40 + h / 2 + row * (h + gapY);
            this.add.graphics()
                .fillStyle(HEX.bgDeep, 0.9).fillRoundedRect(x - w / 2, y - h / 2, w, h, 20)
                .lineStyle(4, EDGES[i % EDGES.length], 1).strokeRoundedRect(x - w / 2, y - h / 2, w, h, 20);
            const name = this.add.text(x, y, category.name, textStyle('name', {fontSize: '30px', align: 'center', wordWrap: {width: w - 30, useAdvancedWrap: true}}))
                .setOrigin(0.5);
            for (let size = 30; name.height > h - 16 && size > 20; ) name.setFontSize(size -= 2);
        });

        // Right under the choices, so the town cast's caption has the bottom to itself.
        this.platedText(HOST_CENTER_X, this.headerBottom + 40 + rows * (h + gapY) + 24, 'The two most picked make the cut, plus one wildcard.',
            textStyle('bodyOnArt', {fontSize: '26px', color: COLORS.cyan}), {padX: 26, padY: 10});

        this.followProgress();
        this.fillSilence('pick_categories', 'shout-out', {after: 6000});
    }
}
