// Witty Bits' actions, sent through the hub's Act for the stage the screen shows (GameSession.act). The names and fields
// are the server's WittyBitsActions.

export const submitAnswer = (session, promptId, text) => session.act('answer', {promptId, text});
export const castVote = (session, answerId) => session.act('vote', {answerId});
export const sendChat = (session, text) => session.act('chat.send', {text});
