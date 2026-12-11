import {narrationEntry} from '../../../narration/registry.js';

// The Witty Bits how-to-play shown on the TV. Plain data: see core/tutorial/TutorialPlayer.js for the step format and
// core/tutorial/animations.js for the named animations. The phones show the same title and caption.
// Each step has an announcer line (`narration`, in ./narration.json) and its caption is the line's exact words.
export const TUTORIAL_STEPS = [
    {
        id: 'welcome',
        type: 'animation',
        animation: 'welcome',
        narration: 'wb_welcome',
        title: narrationEntry('wb_welcome').title,
        caption: narrationEntry('wb_welcome').transcript,
        durationMs: 6000,
    },
    {
        id: 'write',
        type: 'animation',
        animation: 'survey',
        narration: 'wb_write',
        title: narrationEntry('wb_write').title,
        caption: narrationEntry('wb_write').transcript,
        durationMs: 7000,
    },
    {
        id: 'faceoff',
        type: 'animation',
        animation: 'shuffle',
        narration: 'wb_faceoff',
        title: narrationEntry('wb_faceoff').title,
        caption: narrationEntry('wb_faceoff').transcript,
        durationMs: 7000,
    },
    {
        id: 'points',
        type: 'animation',
        animation: 'vote',
        narration: 'wb_points',
        title: narrationEntry('wb_points').title,
        caption: narrationEntry('wb_points').transcript,
        durationMs: 6500,
    },
    {
        id: 'lastbit',
        type: 'animation',
        animation: 'chatter',
        narration: 'wb_lastbit',
        title: narrationEntry('wb_lastbit').title,
        caption: narrationEntry('wb_lastbit').transcript,
        durationMs: 7000,
    },
];
