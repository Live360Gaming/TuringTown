import {PlayerStage} from '../../../../core/stage/PlayerStage.js';
import {hubErrorMessage} from '../../../../core/gameHub.js';
import {createChoiceCard, layoutCardGrid} from '../../../../core/ui/ChoiceCard.js';
import {gridColumns} from '../../../../core/stage/playerMetrics.js';
import {COLORS} from '../../../../core/theme.js';

// Pick up to two categories. Each tap toggles one; the picks are sent as they change.
export class ShoutOutPlayerCategories extends PlayerStage {
    constructor() {
        super('ShoutOutPlayerCategories');
    }

    build() {
        const {categories = [], maxPicks = 2} = this.session.state.data ?? {};
        this.maxPicks = maxPicks;
        this.picked = [];
        this.title = this.addText(`Pick up to ${maxPicks}`, {fontStyle: '800'}).setColor(COLORS.gold);
        this.statusText = this.addText('', {align: 'center'});
        this.cards = categories.map(category => this.createCard(category));
    }

    createCard(category) {
        const card = createChoiceCard(this, category.name, () => this.toggle(category.id));
        card.id = category.id;
        return card;
    }

    toggle(id) {
        if (this.picked.includes(id)) this.picked = this.picked.filter(p => p !== id);
        else {
            this.picked.push(id);
            if (this.picked.length > this.maxPicks) this.picked.shift();
        }
        this.cards.forEach(card => card.setPicked(this.picked.includes(card.id)));
        if (this.picked.length === 0) {
            this.setStatus('Pick at least one.', COLORS.gold);
            return;
        }
        this.session.invoke('ShoutOutCategories', this.picked)
            .then(() => this.setStatus('Got it! You can change your picks until time is up.', COLORS.green))
            .catch(err => this.setStatus(hubErrorMessage(err), COLORS.danger));
    }

    setStatus(text, color = COLORS.text) {
        this.statusText.setText(text).setColor(color);
        this.relayout();
    }

    layout(m) {
        const {content} = this.frame(m);
        this.fitBlock(this.title, m.type.title, content.w);
        this.fitBlock(this.statusText, m.type.small + 1, content.w);
        // One column on a phone, two or three across on a wider or shorter screen.
        const cols = gridColumns(this.cards.length, content.w, m.compact ? 220 : 260, 3);
        layoutCardGrid(this, this.cards, content, cols, m, {before: [this.title], after: [this.statusText], fontSize: m.type.heading});
    }
}
