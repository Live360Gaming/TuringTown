import {narrationEntry} from '../../../narration/registry.js';

// The Turing Town opening on the TV: one line, then straight into play. The rules are taught as they come up (./cues.js).
// Plain data: see core/tutorial/TutorialPlayer.js for the step format and core/tutorial/animations.js for the named
// animations. The caption is the announcer line's exact words; `phone` is the shorter line the phones show.
export const TUTORIAL_STEPS = [
    {
        id: 'hook',
        type: 'animation',
        animation: 'disguise',
        narration: 'tt_hook',
        title: narrationEntry('tt_hook').title,
        caption: narrationEntry('tt_hook').transcript,
        phone: 'An AI is playing too.',
        durationMs: 5000,
    },
];
