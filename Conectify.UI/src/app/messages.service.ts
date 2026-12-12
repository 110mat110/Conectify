import { Injectable } from '@angular/core';

/** Debug log of the app: written to the console, the last few kept for inspection. */
@Injectable({
  providedIn: 'root'
})
export class MessagesService {
  // Bounded - every websocket value adds a message, a wall tablet open for days grew this without end.
  private static readonly maxMessages = 200;
  public allMessages: string[] = [];

  addMessage(message: string): void {
    console.debug(message);
    this.allMessages.push(message);
    if (this.allMessages.length > MessagesService.maxMessages) {
      this.allMessages.splice(0, this.allMessages.length - MessagesService.maxMessages);
    }
  }

  clear(): void {
    this.allMessages = [];
  }
}
