# Runbook: a message waits in the dead-letter queue

`/api/health/queues` answers `503` while an email or push notification that failed every retry waits in a dead-letter queue, or when RabbitMQ can't be reached. It stays `503` until both queues are empty. What else is watched: [Outage alerts](../../Arch/outage-alerts.md).

The messages hold people's email addresses and links from emails. Don't copy them into an issue or a chat.

1. **Find the reason** in the API's log. It says how many messages wait, or why RabbitMQ can't be asked:
   ```sh
   kubectl -n splitzy logs deploy/splitzy-api --since=1h | grep -E "Health check queues|Queue check|DEAD queue|processing failed"
   ```
   `Queue check: can't count queue ... (code 403)` means that the API's RabbitMQ user has no permission for it, `(code 404)` that the queue doesn't exist.
2. **Look at the queues.** `<main>` and `<dlq>` are `MainQueue` and `DeadLetterQueue` of `MessagingService` in the API's settings. Push uses the same names with `.push` at the end.
   ```sh
   kubectl -n messaging exec rabbitmq-0 -- rabbitmqctl list_queues name messages
   ```
3. **Fix the cause first**, for example the mail password. Otherwise the messages come straight back.
4. **Send them again**, or delete them. Links in old emails may have expired, and people can ask for a new one.
   - Send again: this moves all messages back to the main queue and then removes itself. It needs the plugin `rabbitmq_shovel` (`rabbitmq-plugins enable rabbitmq_shovel`).
     ```sh
     kubectl -n messaging exec rabbitmq-0 -- rabbitmqctl set_parameter shovel retry-dead-letters \
       '{"src-protocol":"amqp091","src-uri":"amqp://","src-queue":"<dlq>","src-delete-after":"queue-length","dest-protocol":"amqp091","dest-uri":"amqp://","dest-queue":"<main>"}'
     ```
   - Delete **all** messages of the queue, for good:
     ```sh
     kubectl -n messaging exec rabbitmq-0 -- rabbitmqctl purge_queue <dlq>
     ```
5. The address answers `200` again within a minute.
