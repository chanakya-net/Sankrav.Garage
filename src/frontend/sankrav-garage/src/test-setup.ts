import 'fake-indexeddb/auto';
import { IDBFactory } from 'fake-indexeddb';
import { resetGarageDbConnection } from './app/core/storage/garage-idb';

// Every test starts with an empty phone database.
beforeEach(() => {
  globalThis.indexedDB = new IDBFactory();
  resetGarageDbConnection();
});
