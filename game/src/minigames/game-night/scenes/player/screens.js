import {goodbyeText} from '../../quips.js';
import {saboteurLine} from '../../../../core/lineup.js';
import {NightScreen} from '../../../../core/stage/NightScreen.js';
import {whoWasWho} from '../../../../core/playerName.js';

// The night's own stages on the phone. The TV shows the detail; the phone says where things stand.

export class GameNightPlayerPlanning extends NightScreen {
    constructor() {
        super('GameNightPlayerPlanning');
    }

    lines({order = [], line}) {
        // The same words whether or not there really is a saboteur (see core/lineup.js).
        const saboteur = saboteurLine(this.session.room);
        if (order.length === 0) {
            return {title: 'Game Night', body: 'The AI is choosing tonight\'s games...',
                detail: ['Score more than the AI to win.', saboteur].filter(Boolean).join('\n')};
        }
        return {
            title: 'Tonight\'s games',
            body: order.map((game, i) => `${i + 1}. ${game.title}`).join('\n'),
            detail: [line ? `"${line}"` : '', saboteur].filter(Boolean).join('\n'),
        };
    }
}

export class GameNightPlayerScoreboard extends NightScreen {
    constructor() {
        super('GameNightPlayerScoreboard');
        this.continueLabel = 'Next game';
    }

    lines({next, standings, teams}) {
        const me = this.myPoints(standings);
        return {
            title: 'Scoreboard',
            body: me ? `You have ${me.points} points\n(#${me.rank} of ${me.of})` : '',
            detail: [teams ? `Humans ${teams.humans}  vs  AI ${teams.ai}` : 'Team totals stay secret for now.', next ? `Up next: ${next.title}` : '']
                .filter(Boolean).join('\n'),
        };
    }
}

// Before the Finale: the TV shows the night's highlights; the phone says if this player won an award.
export class GameNightPlayerHighlights extends NightScreen {
    constructor() {
        super('GameNightPlayerHighlights');
        this.continueLabel = 'And the winner is...';
    }

    lines({superlatives = []}) {
        const mine = superlatives.find(s => s.playerId === this.session.you?.id);
        return {
            title: 'Tonight\'s highlights',
            body: mine ? `You won ${mine.title}!` : 'Look at the TV!',
            detail: mine ? mine.reason : 'The winner is next.',
        };
    }
}

export class GameNightPlayerFinale extends NightScreen {
    constructor() {
        super('GameNightPlayerFinale');
        this.continueLabel = 'Back to lobby';
    }

    build() {
        super.build();
        this.quipText = this.addText(goodbyeText(this.session.state.data?.goodbye), {align: 'center', fontStyle: 'italic'});
    }

    blocks() {
        return [this.titleText, this.bodyText, this.detailText, this.quipText, this.errorText];
    }

    layout(m) {
        // Below the night's result, in the same stack.
        this.quipText && this.fitBlock(this.quipText, m.type.small + 1, m.panelW - 2 * m.pad);
        super.layout(m);
    }

    lines({winner, teams = {humans: 0, ai: 0}, roles = [], names = []}) {
        const title = winner === 'Humans' ? 'The humans win the night!' : winner === 'AI' ? 'The AI wins the night!' : 'A perfect tie!';
        const bots = roles.filter(r => r.wasBot).map(r => r.alias);
        const saboteur = roles.find(r => r.saboteur);
        return {
            title,
            body: `Humans ${teams.humans}  vs  AI ${teams.ai}`,
            detail: [
                bots.length ? `The AI was: ${bots.join(', ')}` : '',
                saboteur?.playerId === this.session.you?.id ? 'You were the Saboteur, playing for the AI!'
                    : saboteur ? `${saboteur.alias} was the Saboteur, playing for the AI.` : '',
                ...whoWasWho(roles, names),
            ].filter(Boolean).join('\n'),
        };
    }
}
