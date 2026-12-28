import {buzz} from '../../../../core/haptics.js';
import {NightScreen} from '../../../../core/stage/NightScreen.js';
import {revealElapsed, revealLines, roundFor, TRUTH_AT_MS} from '../../rounds.js';

// What the round did for you: whether you found the AIs, how long you took and what that paid, how many people took your own
// card for an AI's, and where you stand. Only this phone is told. It waits for the TV to turn the cards, so it never gives the moment away.
export class TuringTownPlayerReveal extends NightScreen {
    constructor() {
        super('TuringTownPlayerReveal');
    }

    build() {
        const wait = TRUTH_AT_MS - revealElapsed(this.session.msIntoStage(), this.session.msLeft());
        this.turned = wait <= 0;
        super.build();
        this.timerText.setVisible(false);
        this.listen(this.session, 'yours', () => this.show());
        if (this.turned) return;

        const visit = this.visit;
        this.time.delayedCall(wait, () => {
            if (!this.isCurrent(visit)) return;
            this.turned = true;
            this.show();
            if (roundFor(this.session.state.data ?? {}, this.session.yours()).found) buzz([60, 40, 60]);
        });
    }

    lines(data) {
        return revealLines(data, this.session.yours(), this.turned);
    }
}
