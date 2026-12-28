import {HOST_HEIGHT, HOST_WIDTH} from '../../constants.js';
import {HostStage} from './HostStage.js';
import {TutorialPlayer} from '../tutorial/TutorialPlayer.js';
import {createTextButton} from '../ui/Button.js';
import {hubErrorMessage} from '../gameHub.js';
import {COLORS, textStyle} from '../theme.js';

// How long after the intro the town cast speaks up, if the game has not started by then.
const WARM_UP_MS = 1500;

/**
 * A game's how-to-play on the TV: plays the game's tutorial steps (core/tutorial/TutorialPlayer.js), reports each step
 * so the phones follow along (PlayerTutorial), and says when it is over. The host can skip it here, the leader from
 * their phone. Each game subclasses this with its scene key, its steps and its title; `prepare()` runs before the
 * first step.
 */
export class HostTutorial extends HostStage {
    constructor(key, steps, title) {
        super(key);
        this.steps = steps;
        this.tutorialTitle = title;
    }

    /** Anything to do before the first step. */
    prepare() {}

    build() {
        this.setTitle(this.tutorialTitle);
        // The server's safety time limit for the tutorial is not worth showing.
        this.timerText.setVisible(false);
        this.prepare();

        this.tutorial = new TutorialPlayer(this, this.steps, {
            onStep: step => this.report('TutorialStep', step),
            onDone: () => {
                this.report('TutorialDone');
                // The game starts at once, unless the AI is still writing for it: then someone keeps the room company.
                this.sayGag('warming_up', 'game-night', WARM_UP_MS);
            },
        });
        // Above the buttons.
        this.gagBottom = HOST_HEIGHT - 80;
        this.tutorial.start(0);

        createTextButton(this, HOST_WIDTH - 112, HOST_HEIGHT - 40, 'Skip intro', () => this.tutorial.finish(), {width: 180, height: 50, fontSize: '22px'});
        this.platedText(0, HOST_HEIGHT - 40, 'The first player can skip from their phone', textStyle('meta', {fontSize: '18px', color: COLORS.textMuted}),
            {padX: 14, padY: 8}).setOrigin(0, 0.5).setX(44);
        this.events.once('shutdown', () => this.tutorial.destroy());
    }

    report(method, ...args) {
        this.session.invoke(method, ...args).catch(err => console.warn(hubErrorMessage(err)));
    }
}
