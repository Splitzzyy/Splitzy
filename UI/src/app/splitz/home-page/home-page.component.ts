import { Component, OnInit } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { androidAppUrl } from '../../shared/android-app';
import { IconComponent } from '../../shared/icon.component';
import { TileComponent } from '../../shared/tile.component';
import { SplitzService } from '../services/splitz.service';
import { ExpenseCategory } from '../splitz.model';

@Component({
  selector: 'app-home-page',
  imports: [IconComponent, RouterLink, TileComponent],
  templateUrl: './home-page.component.html'
})
export class HomePageComponent implements OnInit {
  readonly androidAppUrl = androidAppUrl;
  readonly travel = ExpenseCategory.Travel;

  // The picture: 12,400 paid, minus a quarter of 19,800, is the 7,450 to get back
  readonly expenses = [
    { name: 'Hotel stay', paidBy: 'You', amount: '₹12,400.00' },
    { name: 'Dinner at the shack', paidBy: 'Meera', amount: '₹3,860.00' },
    { name: 'Scooter rental', paidBy: 'Kabir', amount: '₹2,400.00' },
    { name: 'Fuel', paidBy: 'Dev', amount: '₹1,140.00' }
  ];

  readonly coloredCards = [
    { title: 'Several people paid', text: 'Record who put in what, then split it equally or by exact amounts.', icon: 'users', colors: 'bg-travel-bg text-travel' },
    { title: 'See where it goes', text: 'Spending by month and category for every group, with your share worked out.', icon: 'receipt-text', colors: 'bg-tint text-on-tint' },
    { title: 'Fewer payments', text: 'Debts inside a group are simplified, so everyone settles up with fewer transfers.', icon: 'arrow-left-right', colors: 'bg-get-bg text-get' }
  ] as const;

  readonly cards = [
    { title: 'Polite reminders', text: 'Send a reminder by email, with the exact amount owed.', icon: 'bell' },
    { title: 'One link to join', text: 'Drop the invite link in your group chat. No typing in emails.', icon: 'link' },
    { title: 'Take it with you', text: 'Export a group to a CSV file that opens in Excel.', icon: 'download' }
  ] as const;

  constructor(private router: Router, private splitzService: SplitzService) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.router.navigateByUrl('/dashboard', { replaceUrl: true });
  }
}
