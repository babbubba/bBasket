import { NgTemplateOutlet } from '@angular/common';
import { Component, ElementRef, computed, inject, linkedSignal, signal, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, PRIMARY_OUTLET, Router, RouterLink, RouterOutlet } from '@angular/router';
import { IonApp, IonContent, IonIcon } from '@ionic/angular';
import {
  cameraOutline, chevronBackOutline, chevronDownOutline, chevronForwardOutline, closeOutline,
  documentTextOutline, ellipsisHorizontalOutline, gridOutline, hardwareChipOutline, heartOutline,
  homeOutline, logOutOutline, menuOutline, personCircleOutline, receiptOutline, settingsOutline,
  shieldCheckmarkOutline, trendingUpOutline, walletOutline,
} from 'ionicons/icons';
import { filter, map } from 'rxjs';
import { Session } from './auth/session';
import { Theme } from './theme';

interface Destination {
  label: string;
  path: string;
  icon: string;
  view?: 'scontrini' | 'acquisisci';
  workspace?: boolean;
  capability?: string;
}

const overview: Destination = { label: 'Panoramica', path: '/', icon: homeOutline };
const receipts: Destination = { label: 'Scontrini', path: '/', view: 'scontrini', icon: receiptOutline };
const capture: Destination = { label: 'Scansiona', path: '/', view: 'acquisisci', icon: cameraOutline, workspace: true };
const market: Destination = { label: 'Prezzi', path: '/prezzi', icon: trendingUpOutline, workspace: true };
const settings: Destination = { label: 'Impostazioni', path: '/impostazioni', icon: settingsOutline };
const personal: Destination[] = [
  overview,
  receipts,
  { label: 'La mia spesa', path: '/spesa', icon: walletOutline, workspace: true },
  market,
  { label: 'Nutrizione', path: '/nutrizione', icon: heartOutline },
];
const catalog: Destination[] = [
  { label: 'Prodotti', path: '/catalogo', icon: gridOutline },
  { label: 'Proposte', path: '/proposte', icon: documentTextOutline },
  { label: 'Revisione catalogo', path: '/revisione-catalogo', icon: shieldCheckmarkOutline, capability: 'CatalogCurator' },
  { label: 'Amministrazione AI', path: '/admin/ai', icon: hardwareChipOutline, capability: 'AiConfigurationAdmin' },
];
const destinations = [...personal, ...catalog, capture, settings];

@Component({
  selector: 'app-root',
  imports: [IonApp, IonContent, IonIcon, NgTemplateOutlet, RouterLink, RouterOutlet],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly navigationDialog = viewChild<ElementRef<HTMLDialogElement>>('navigationDialog');
  private readonly accountDialog = viewChild<ElementRef<HTMLDialogElement>>('accountDialog');
  private readonly location = toSignal(this.router.events.pipe(
    filter(event => event instanceof NavigationEnd),
    map(event => {
      this.navigationDialog()?.nativeElement.close();
      this.accountDialog()?.nativeElement.close();
      return this.router.parseUrl(event.urlAfterRedirects);
    }),
  ), { initialValue: this.router.parseUrl(this.router.url) });
  private readonly path = computed(() => '/' + (this.location().root.children[PRIMARY_OUTLET]?.segments
    .map(segment => segment.path).join('/') ?? ''));
  protected readonly receiptDetail = computed(() => this.path() === '/' && !!this.location().queryParamMap.get('scontrino'));
  protected readonly activeDestination = computed(() => {
    const path = this.path();
    if (path === '/') {
      if (this.receiptDetail()) return receipts;
      const view = this.location().queryParamMap.get('vista');
      return view === capture.view ? capture : view === receipts.view ? receipts : overview;
    }
    return destinations.find(item => path === item.path || path.startsWith(item.path + '/'));
  });

  protected readonly theme = inject(Theme);
  protected readonly showShell = computed(() => !!this.session.principal() && this.path() !== '/accedi');
  protected readonly pageTitle = computed(() => {
    if (this.receiptDetail()) return 'Dettaglio scontrino';
    if (this.activeDestination() === capture) return 'Acquisisci scontrino';
    return this.activeDestination()?.label ?? 'Area personale';
  });
  /** Scelta esplicita dell'utente fuori dalla revisione; durante la revisione la barra si comprime da sola. */
  private readonly userCollapsed = signal(false);
  // Reset on every entry into a review: a manual expansion lasts only for that review (S7).
  private readonly reviewCollapsed = linkedSignal({ source: this.receiptDetail, computation: () => true });
  protected readonly collapsed = computed(() => this.receiptDetail() ? this.reviewCollapsed() : this.userCollapsed());
  protected readonly overlay = signal<'navigation' | 'account' | null>(null);
  protected readonly icons = {
    chevronBackOutline, chevronDownOutline, chevronForwardOutline, closeOutline, ellipsisHorizontalOutline,
    logOutOutline, menuOutline, personCircleOutline, settingsOutline,
  };
  protected readonly groups = computed(() => [
    { label: 'Area personale', items: personal.filter(item => this.canShow(item)) },
    { label: 'Catalogo e gestione', items: catalog.filter(item => this.canShow(item)) },
  ]);
  protected readonly mobileLinks = computed(() => [
    { item: overview, label: 'Home' },
    { item: receipts, label: 'Scontrini' },
    { item: capture, label: 'Scansiona' },
    { item: market, label: 'Prezzi' },
  ].filter(({ item }) => this.canShow(item)));
  protected readonly isMoreActive = computed(() => {
    const active = this.activeDestination();
    return !!active && active !== settings && !this.mobileLinks().some(({ item }) => item === active);
  });

  private canShow({ workspace, capability }: Destination): boolean {
    const principal = this.session.principal();
    return !!principal && (!workspace || !!principal.workspaceId)
      && (!capability || principal.capabilities.includes(capability));
  }

  protected toggleSidebar(): void {
    if (this.receiptDetail()) this.reviewCollapsed.update(value => !value);
    else this.userCollapsed.update(value => !value);
  }

  protected isMobileDestination(item: Destination): boolean {
    return item === overview || item === receipts || item === market;
  }

  protected openOverlay(dialog: HTMLDialogElement, name: 'navigation' | 'account'): void {
    if (dialog.open) return;
    dialog.showModal();
    this.overlay.set(name);
  }

  protected dismissBackdrop(event: MouseEvent, dialog: HTMLDialogElement): void {
    if (event.target === dialog) dialog.close();
  }

  protected async signOut(): Promise<void> {
    this.accountDialog()?.nativeElement.close();
    const completion = this.session.signOut();
    await this.router.navigateByUrl('/accedi', { replaceUrl: true });
    await completion;
  }
}
