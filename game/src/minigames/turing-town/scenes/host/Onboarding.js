import {HOST_CENTER_Y} from '../../../../constants.js';
import {HostStage} from '../../../../core/stage/HostStage.js';

// Everyone fills in the onboarding form on their phone. Answers are private, so the TV only shows progress.
export class TuringTownHostOnboarding extends HostStage {
    constructor() {
        super('TuringTownHostOnboarding');
    }

    build() {
        this.setTitle('Get to know each other');
        this.setInstruction('Answer the questions on your phone');
        // Only humans fill in the form, so the total would tell the room how many bots there are: show the count only.
        this.followProgress((done, total) => this.setProgress(done, total, {countOnly: true}));

        this.createRosterRow(HOST_CENTER_Y + 190);
    }
}
