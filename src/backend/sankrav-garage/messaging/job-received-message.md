# Job received message: what is done and what is pending

Status on 2026-12-24. The code is finished and reviewed. It cannot send yet: messaging is off by default, and the template still has to be published to Garage.

Technical details are in the [handoff](garage-messaging-handoff.md) and the [architecture guide](../architecture_doc/architecture.md#customer-messages).

## Done

### Sending the message

- A **Send** button on the job's Intake tab, on web and Android, for Owner, Manager and Adviser. Nothing is sent until someone presses it.
- The message tells the customer that the workshop has the vehicle, and gives the job number and the workshop's phone number.
- The message is saved first and sent in the background. If Sankrav Messages is down, Garage tries again for up to 6 hours.
- The screen shows the progress: waiting, being sent, sent, delivered, read, not sent, or not confirmed.
- The job history records that a message was asked for, and by whom.
- Everything is translated into the app's nine languages.

Code: [web](../../../frontend/sankrav-garage/src/app/features/jobs/detail/job-messages.component.ts) · [Android](../../../mobile/android/app/src/main/java/com/sankrav/garage/features/jobs/JobMessages.kt) · [API](../Sankrav.Garage.Api/Controllers/JobMessagesController.cs) · [saving](../Sankrav.Garage.Infrastructure/Persistence/Repositories/JobMessagePersistence.cs) · [background sender](../Sankrav.Garage.Infrastructure/Notifications/Messaging/JobMessageDispatcher.cs) · [template filling](../Sankrav.Garage.Application/Features/Messages/JobMessageComposer.cs) · [database table](../Sankrav.Garage.Infrastructure/Persistence/Migrations/20261224142049_JobMessages.cs)

### Phone numbers

- Staff type the 10 digits. Garage saves `98765 43210` as `+91 98765 43210`.
- Only Indian mobile numbers can get a message. Other numbers can still be saved on a customer.
- Customers saved earlier with 10 digits can get messages too. Adding `+91` to them does not count as a contact change.

Code: [phone rules](../Sankrav.Garage.Domain/Common/ContactNormalization.cs) · [customer](../Sankrav.Garage.Domain/Entities/Customer.cs) · [Android](../../../mobile/android/app/src/main/java/com/sankrav/garage/core/text/PhoneFormat.kt)

### Protection against mistakes

- The same message goes to a number once per job. Staff can send it again only if it clearly failed.
- If it is not clear whether a message arrived, the screen says "Not confirmed" and offers no second send.
- If the customer's number changed after the screen was opened, nothing is sent. Staff see the new number first.
- A workshop can see and send only its own messages.

### Review and tests

- The Sankrav Messages session reviewed the code four times. It raised 18 points. 17 were fixed, 1 was answered with reasons, and the last review had no findings.
- Passing: 703 backend, 262 web and 449 Android tests, with builds and lint. All checks of [pull request 21](https://github.com/chanakya-net/Sankrav.Garage/pull/21) passed too, including the browser tests, the Android emulator tests and the mobile icon check.

Tests: [backend flow](../../tests/sankrav-garage/integration/Sankrav.Garage.Integration.Tests/Tests/JobMessageIntegrationTests.cs) · [web](../../../frontend/sankrav-garage/src/app/features/jobs/detail/job-messages.spec.ts) · [Android](../../../mobile/android/app/src/test/java/com/sankrav/garage/JobMessagesTest.kt)

## Pending

### Before the first message can be sent locally

- [ ] Publish the approved template `garage_job_received` to Garage in Sankrav Messages, then restart Garage. The Messages session reported it as approved by Meta on 2026-12-24.
- [ ] Turn messaging on locally ([setup](../README.md#customer-messages)).
- [ ] Try the button on a real screen, on web and Android, and send one message to the allowlisted test number.

### Before it works on Azure

- [ ] **Owner's decision:** Messages on Azure refuses a message without a recorded customer consent. Garage asks for none, so either that rule changes in Messages or Garage starts asking.
- [ ] Add the messaging settings and the three secrets for Garage. That environment sends real WhatsApp messages.
- [ ] Approve the deployment after the merge. It updates the database (migrations `MessageTemplates` and `JobMessages`) and the access rights.
- [ ] Check that the template is approved and published there. This is separate from the local setup.

### Checks not done yet

- [ ] A browser or emulator test that presses the new button. The existing ones do not cover it.
- [ ] A check of the new wording in the eight Indian languages by someone who speaks them.

### Later

- [ ] The other five messages: estimate ready, job delayed, vehicle ready, document ready and job cancelled. Their templates were submitted, and approval was still pending when last checked.
- [ ] Buttons with links, for the estimate and document messages.
- [ ] Refresh the templates without restarting Garage.
- [ ] Delete old message rows. They hold customer numbers and are kept for now.
- [ ] The background search for waiting messages can read whole rows across workshops, like Garage's other background jobs. Narrow it for all of them together.
