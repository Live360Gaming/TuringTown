// Turing Town's actions, sent through the hub's Act for the stage the screen shows (GameSession.act). Each resolves when
// the server took it and rejects with the server's words when it did not. The names and fields are the server's
// TuringTownActions.

export const submitOnboarding = (session, answers) => session.act('onboarding', {answers});
export const submitRapidAnswer = (session, questionId, text) => session.act('rapid-answer', {questionId, text});
export const submitHotTopic = (session, text) => session.act('hot-topic', {text});
export const transitionDone = (session, beat) => session.act('transition-done', {beat});
export const sendChat = (session, text) => session.act('chat.send', {text});
export const castVote = (session, target) => session.act('vote', {target});
