import { ElementRef, NgZone, Renderer2 } from '@angular/core';

/**
 * Open/close state of the radial ("pie") menu of a compact map pin.
 *
 * The menu opens from a click, a right click or a long press, and closes on a click anywhere
 * outside the pin or on Escape. The document listeners are attached only while the menu is open,
 * so a dashboard full of pins does not keep dozens of global listeners around.
 */
export class PinMenu {
  isOpen = false;

  private static readonly LongPressMs = 450;
  private pressTimer?: ReturnType<typeof setTimeout>;
  private swallowNextClick = false;
  private unlisten: (() => void)[] = [];

  /**
   * @param onChange Told whenever the menu opens or closes - a map cluster follows the menus of its pins.
   * @param contains What counts as a click inside; the host element by default. A cluster's menu spans
   * several pins that are not inside one another.
   */
  constructor(private host: ElementRef<HTMLElement>, private renderer: Renderer2, private zone: NgZone,
    private onChange?: (open: boolean) => void, private contains?: (target: Node) => boolean) {}

  open(): void {
    if (this.isOpen) return;
    this.isOpen = true;
    this.unlisten = [
      this.renderer.listen('document', 'pointerdown', (ev: PointerEvent) => {
        if (!this.isInside(ev.target as Node)) this.close();
      }),
      this.renderer.listen('document', 'keydown', (ev: KeyboardEvent) => {
        if (ev.key === 'Escape') this.close();
      }),
    ];
    this.onChange?.(true);
  }

  close(): void {
    const wasOpen = this.isOpen;
    this.isOpen = false;
    this.unlisten.forEach(u => u());
    this.unlisten = [];
    if (wasOpen) this.onChange?.(false);
  }

  private isInside(target: Node): boolean {
    return this.contains ? this.contains(target) : this.host.nativeElement.contains(target);
  }

  toggle(): void {
    this.isOpen ? this.close() : this.open();
  }

  /** Right click opens the menu instead of the browser's context menu. */
  contextMenu(ev: MouseEvent): void {
    ev.preventDefault();
    this.open();
  }

  /** Long press (touch screens) opens the menu; the click that follows the release is swallowed. */
  pressStart(ev: PointerEvent): void {
    if (ev.button !== 0) return;
    this.pressEnd();
    this.pressTimer = setTimeout(() => this.zone.run(() => {
      this.pressTimer = undefined;
      this.swallowNextClick = true;
      this.open();
    }), PinMenu.LongPressMs);
  }

  pressEnd(): void {
    if (this.pressTimer) {
      clearTimeout(this.pressTimer);
      this.pressTimer = undefined;
    }
  }

  /** True when the click only ends a long press and must not trigger the pin's action. */
  consumeClick(): boolean {
    if (!this.swallowNextClick) return false;
    this.swallowNextClick = false;
    return true;
  }

  destroy(): void {
    this.pressEnd();
    this.close();
  }

  /**
   * Angle (deg) of item i of n around the pin, the first one straight above it.
   * The CSS turns it into a position on the ring.
   */
  static angle(i: number, n: number): number {
    return -90 + (i * 360) / Math.max(n, 1);
  }
}
