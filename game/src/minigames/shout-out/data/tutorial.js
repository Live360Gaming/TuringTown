import {narrationEntry} from '../../../narration/registry.js';

// The Shout Out opening on the TV: one line, then straight into play. The rules are taught as they come up (./cues.js).
// Plain data: see core/tutorial/TutorialPlayer.js for the step format and core/tutorial/animations.js for the named
// animations. The caption is the announcer line's exact words; `phone` is the shorter line the phones show.
export const TUTORIAL_STEPS = [
    {
        id: 'welcome',
        type: 'animation',
        animation: 'welcome',
        narration: 'so_hook',
        title: narrationEntry('so_hook').title,
        caption: narrationEntry('so_hook').transcript,
        phone: 'Buzz-in trivia. Fastest finger wins.',
        durationMs: 5000,
    },
];
