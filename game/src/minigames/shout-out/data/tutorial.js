import {narrationEntry} from '../../../narration/registry.js';

// The Shout Out how-to-play shown on the TV. Plain data: see core/tutorial/TutorialPlayer.js for the step format and
// core/tutorial/animations.js for the named animations. The phones show the same title and caption.
// Each step has an announcer line (`narration`, in ./narration.json) and its caption is the line's exact words.
export const TUTORIAL_STEPS = [
    {
        id: 'welcome',
        type: 'animation',
        animation: 'welcome',
        narration: 'so_welcome',
        title: narrationEntry('so_welcome').title,
        caption: narrationEntry('so_welcome').transcript,
        durationMs: 6500,
    },
    {
        id: 'categories',
        type: 'animation',
        animation: 'survey',
        narration: 'so_categories',
        title: narrationEntry('so_categories').title,
        caption: narrationEntry('so_categories').transcript,
        durationMs: 6500,
    },
    {
        id: 'buzz',
        type: 'animation',
        animation: 'chatter',
        narration: 'so_buzz',
        title: narrationEntry('so_buzz').title,
        caption: narrationEntry('so_buzz').transcript,
        durationMs: 7000,
    },
    {
        id: 'answer',
        type: 'animation',
        animation: 'vote',
        narration: 'so_answer',
        title: narrationEntry('so_answer').title,
        caption: narrationEntry('so_answer').transcript,
        durationMs: 7000,
    },
    {
        id: 'double',
        type: 'animation',
        animation: 'shuffle',
        narration: 'so_double',
        title: narrationEntry('so_double').title,
        caption: narrationEntry('so_double').transcript,
        durationMs: 6000,
    },
];
