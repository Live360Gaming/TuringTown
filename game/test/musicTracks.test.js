import assert from 'node:assert/strict';
import {test} from 'node:test';
import {stageTracks, TRACK, TRACKS} from '../src/core/musicTracks.js';
import {trackFor as turingTown} from '../src/minigames/turing-town/music.js';
import {trackFor as night} from '../src/minigames/game-night/music.js';
import {trackFor as wittyBits} from '../src/minigames/witty-bits/music.js';
import {trackFor as shoutOut} from '../src/minigames/shout-out/music.js';
import {trackFor as closeCall} from '../src/minigames/close-call/music.js';

test('every named track has a file', () => {
    for (const key of Object.values(TRACK)) assert.ok(TRACKS[key], `${key} is in TRACKS`);
});

test('a stage table gives its track, a function of the state, or silence', () => {
    const trackFor = stageTracks({A: TRACK.lobby, B: state => (state.data?.won ? TRACK.victory : null)});
    assert.equal(trackFor({stage: 'A'}), TRACK.lobby);
    assert.equal(trackFor({stage: 'B', data: {won: true}}), TRACK.victory);
    assert.equal(trackFor({stage: 'B', data: {}}), null);
    assert.equal(trackFor({stage: 'Missing'}), null);
    assert.equal(trackFor(null), null);
    // A stage named like an Object property is not a track.
    assert.equal(trackFor({stage: 'toString'}), null);
    assert.equal(trackFor({stage: 'constructor'}), null);
});

test('the results music follows the winner, from the humans\' side', () => {
    assert.equal(turingTown({stage: 'Results', data: {winner: 'Humans'}}), TRACK.victory);
    assert.equal(turingTown({stage: 'Results', data: {winner: 'Bots'}}), TRACK.defeat);
    assert.equal(turingTown({stage: 'Results', data: {}}), null);
    assert.equal(night({stage: 'Finale', data: {winner: 'AI'}}), TRACK.defeat);
    assert.equal(night({stage: 'Finale', data: {winner: 'Humans'}}), TRACK.victory);
});

test('every game picks only tracks that exist', () => {
    const stages = ['Lobby', 'Tutorial', 'Planning', 'Scoreboard', 'Highlights', 'Onboarding', 'RapidFire', 'HotTopic',
        'Transition', 'Discussion', 'Voting', 'Reveal', 'Writing', 'Matchup', 'MatchupResult', 'Categories', 'Question',
        'Buzzed', 'AnswerReveal', 'Guess', 'Spread', 'Podium', 'Results', 'Finale'];
    for (const trackFor of [turingTown, night, wittyBits, shoutOut, closeCall]) {
        for (const stage of stages) {
            const track = trackFor({stage, data: {}});
            if (track !== null) assert.ok(TRACKS[track], `${stage} plays a known track`);
        }
    }
});
