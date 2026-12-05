## DONE
- see changelog 

## Active
- next

## TODO
- mars server onnx runtime
- signalR stateless support
    - elastic search
    - aws web socket gateway
    - steve?
- move neural net inference to client
    - web assembly bridge?
    - AOT native bridge?
- move analysis component
- subscription support
    - steve?
- client UI/UX
    - armin?
    - beta test inputs > collect them

## Open Points
- invite friend by link
- leaderboard lambda?
- async game/match/rating stat processing by client
    - prepare api gateway
    - client side workflow
    - match equity/stats after match :: win percentage to user
- enable dead letter queue
- fifo queue for stats update
- tavla hit and run rule?
- hedge hog as default net benchmark
- risk averse training policy (pwin, gwin, bgwin)
- play a match with pauses
- export matches to sgf/.mat format
- tournament mode
- Chat
- Spectator mode
- replay system
- auto pass if no legal moves are available
- auto move if only one legal move is available
- game paused event
- turn timer event (auto-pass, auto-ff, ff-on-timeout, bot-move)
- analytics hook
- blunder database > quiz (subscription)
- hide pip count (option and in ranked mode)

## Functional Gap in Client
- rating change url for match ended event
- ranked should only be 7pts matches