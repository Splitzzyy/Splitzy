import { ExpenseCategory } from '../splitz.model';

// The Android app guesses with the same words and rules (splitzy-android-app#84). Change both, with an example in both tests.
const categoryKeywords: Record<number, string[]> = {
  [ExpenseCategory.Food]: [
    // Meals
    'dinner', 'lunch', 'breakfast', 'brunch', 'supper', 'meal', 'eating', 'food', 'snack', 'tiffin', 'dabba', 'mess',
    // Restaurants & Apps
    'restaurant', 'cafe', 'cafeteria', 'dhaba', 'canteen', 'eatery', 'swiggy', 'zomato', 'blinkit', 'zepto', 'mcdonalds', 'kfc', 'dominos', 'starbucks',
    // Beverages
    'coffee', 'tea', 'chai', 'juice', 'smoothie', 'milkshake', 'lassi', 'buttermilk', 'milk', 'water bottle', 'drink', 'beer', 'bar', 'pub',
    // Fast Food
    'pizza', 'burger', 'sandwich', 'wrap', 'roll', 'noodles', 'pasta', 'momos', 'pav bhaji', 'vada pav', 'samosa', 'steak',
    // Indian Food
    'biryani', 'curry', 'dal', 'sabzi', 'roti', 'paratha', 'idli', 'dosa', 'poha', 'upma', 'thali', 'paneer',
    // Grocery
    'groceries', 'grocery', 'supermarket', 'vegetable', 'fruit', 'bread', 'egg', 'ration', 'provision', 'kirana', 'instamart', 'bigbasket', 'dmart',
    'sabji', 'bhaji', 'oil', 'ghee', 'butter', 'cheese', 'curd', 'dahi', 'sauce', 'ketchup', 'jam', 'honey', 'rice', 'atta', 'flour', 'sugar', 'salt',
    'masala', 'spice', 'onion', 'potato', 'potatoes', 'tomato', 'tomatoes', 'aloo', 'mango', 'banana', 'chicken', 'mutton', 'fish', 'prawn',
    'maggi', 'biscuit', 'cookie', 'chips', 'namkeen', 'puri', 'chutney', 'pickle', 'oats', 'cornflakes',
    'besan', 'soya', 'mushroom', 'ginger', 'garlic', 'coriander', 'nashta', 'khana', 'dudh', 'anda', 'chaat', 'jamun', 'shawarma', 'sushi', 'ramen',
    'haldiram', 'eatsure', 'cola', 'coke', 'pepsi', 'red bull', 'wine', 'whisky', 'vodka', 'rum', 'water can',
    // Bakery & Sweets
    'bakery', 'cake', 'pastry', 'sweets', 'mithai', 'chocolate', 'ice cream', 'dessert',
    // Others
    'takeout', 'takeaway', 'delivery', 'order food', 'cooking gas', 'packaged food'
  ],

  [ExpenseCategory.Travel]: [
    // Air
    'flight', 'airline', 'airways', 'airport', 'indigo', 'air india', 'spicejet', 'vistara',
    // Stays
    'hotel', 'airbnb', 'resort', 'hostel', 'oyo', 'makemytrip', 'goibibo', 'yatra', 'lodge', 'guesthouse', 'homestay', 'houseboat',
    // Trip
    'vacation', 'trip', 'holiday', 'tour', 'travel', 'journey', 'itinerary', 'sightseeing', 'trek', 'scuba', 'paragliding', 'cruise', 'ferry', 'excursion', 'pilgrimage',
    // Documents
    'visa', 'passport', 'travel insurance',
    // Booking
    'booking', 'reservation', 'ticket', 'cleartrip',
    // Misc
    'luggage', 'backpack', 'roaming', 'forex', 'currency exchange', 'travel kit'
  ],

  [ExpenseCategory.Utilities]: [
    // Core
    'electricity', 'bijli', 'garbage', 'cylinder', 'newspaper', 'fibernet', 'water', 'gas', 'lpg', 'pipeline gas', 'utility', 'bill',
    // Internet & Phone
    'internet', 'wifi', 'broadband', 'jio', 'airtel', 'bsnl', 'vi', 'vodafone', 'idea',
    'recharge', 'mobile recharge', 'phone recharge', 'mobile bill', 'phone bill', 'postpaid', 'prepaid', 'data plan', 'talktime',
    // Other Utilities
    'dth', 'tata sky', 'dish tv', 'cable tv', 'landline', 'piped water', 'sewage', 'property tax',
    'society charges', 'maintenance charges', 'generator', 'inverter battery'
  ],

  [ExpenseCategory.Entertainment]: [
    // OTT
    'netflix', 'prime video', 'hotstar', 'disney', 'sony liv', 'zee5', 'jiocinema', 'mxplayer',
    'youtube premium', 'apple tv', 'voot', 'aha',
    // Music
    'spotify', 'gaana', 'wynk', 'jiosaavn', 'apple music', 'concert', 'live music',
    // Movies & Events
    'movie', 'cinema', 'bookmyshow', 'theatre', 'multiplex', 'pvr', 'inox', 'film',
    // Gaming
    'game', 'gaming', 'playstation', 'xbox', 'steam', 'pubg', 'battleground', 'esports',
    // Others
    'subscription', 'streaming', 'amusement', 'park', 'event', 'show', 'standup', 'comedy', 'circus', 'carnival',
    'turf', 'cricket', 'badminton', 'chess', 'club', 'escape room', 'bowling', 'arcade', 'museum', 'match'
  ],

  [ExpenseCategory.Housing]: [
    // Rent & Ownership
    'rent', 'kiraya', 'deposit', 'mortgage', 'emi', 'lease', 'security deposit', 'advance rent', 'pgrent', 'pg',
    // Property
    'apartment', 'flat', 'house', 'home', 'villa', 'plot', 'studio',
    // Maintenance
    'maintenance', 'repair', 'plumber', 'electrician', 'carpenter', 'painter', 'renovation', 'construction',
    'whitewash', 'flooring', 'tiling', 'waterproofing',
    // Appliances
    'fridge', 'refrigerator', 'washing machine', 'ac', 'air conditioner', 'microwave',
    'gas stove', 'chimney', 'geyser', 'water heater', 'fan', 'cooler', 'tv',
    // Furnishing
    'furniture', 'sofa', 'bed', 'mattress', 'wardrobe', 'curtains', 'interior', 'decor',
    // Help
    'bulb', 'dustbin', 'mop', 'detergent', 'dishwash', 'key', 'painting', 'bai', 'cook', 'maid', 'housekeeper', 'watchman', 'cleaning', 'pest control'
  ],

  [ExpenseCategory.Healthcare]: [
    // Consultation
    'doctor', 'physician', 'specialist', 'clinic', 'hospital', 'dentist', 'ophthalmologist',
    'dermatologist', 'gynecologist', 'pediatrician', 'consultation', 'checkup',
    // Medicine
    'medicine', 'crocin', 'paracetamol', 'bandage', 'first aid', 'vitamin', 'condom', 'sanitary pad', 'tablet', 'capsule', 'syrup', 'injection', 'prescription', 'pharmacy',
    'medplus', 'apollo pharmacy', 'netmeds', '1mg', 'pharmeasy',
    // Tests & Scans
    'lab test', 'blood test', 'x-ray', 'mri', 'scan', 'ecg', 'ultrasound', 'pathology',
    // Insurance & Wellness
    'health insurance', 'mediclaim', 'insurance', 'therapy', 'physiotherapy',
    'mental health', 'counselling', 'vaccination', 'medical', 'surgery', 'emergency',
    // Optical & Dental
    'glasses', 'spectacles', 'lenses', 'eye care', 'braces', 'dental', 'root canal'
  ],

  [ExpenseCategory.Shopping]: [
    // E-commerce
    'shopping', 'decathlon', 'ikea', 'croma', 'decoration', 'amazon', 'flipkart', 'meesho', 'myntra', 'ajio', 'nykaa', 'snapdeal', 'tata cliq', 'reliance digital',
    // Clothing
    'clothing', 'clothes', 'shirt', 'tshirt', 'jeans', 'trousers', 'dress', 'saree', 'kurta',
    'ethnic wear', 'formal wear', 'jacket', 'sweater', 'hoodie', 'leggings', 'shorts', 'skirt',
    // Footwear
    'shoes', 'sandals', 'slippers', 'sneakers', 'heels', 'boots', 'chappal',
    // Accessories
    'bag', 'purse', 'wallet', 'watch', 'sunglasses', 'jewellery', 'belt', 'cap', 'hat',
    // Retail
    'mall', 'store', 'showroom', 'boutique', 'market', 'bazaar', 'purchase', 'order', 'delivery',
    // Electronics
    'mobile', 'phone', 'laptop', 'tablet', 'earphones', 'earbuds', 'headphones', 'power bank', 'charger', 'cable', 'accessories',
    // Home Items
    'utensils', 'cookware', 'bedsheet', 'towel', 'household'
  ],

  [ExpenseCategory.Transportation]: [
    // Ride Apps
    'uber', 'ola', 'rapido', 'namma yatri', 'bluemart', 'indrive',
    // Modes
    'taxi', 'cab', 'driver', 'bolt', 'challan', 'vande bharat', 'cycle', 'auto', 'rickshaw', 'bus', 'metro', 'train', 'local train', 'subway',
    'bicycle', 'bike', 'scooter', 'scooty', 'bike taxi', 'two wheeler', 'car',
    // Fuel & Vehicle
    'petrol', 'diesel', 'fuel', 'cng', 'ev charging', 'vehicle service', 'car service',
    'car wash', 'tyre', 'puncture', 'oil change', 'engine oil', 'car repair',
    // Payments
    'parking', 'toll', 'fastag', 'commute', 'pass', 'monthly pass', 'season ticket',
    // Long Distance
    'irctc', 'redbus', 'bus ticket', 'train ticket'
  ],

  [ExpenseCategory.Education]: [
    // Institutions
    'school', 'library', 'college', 'university', 'institute', 'coaching', 'tuition',
    // Fees
    'fee', 'fees', 'hostel fee', 'admission', 'exam fee', 'registration', 'annual fee', 'semester fee',
    // Online Learning
    'course', 'udemy', 'coursera', 'unacademy', 'byjus', 'vedantu', 'upgrad', 'skillshare',
    'linkedin learning', 'pluralsight', 'edx', 'khan academy',
    // Materials
    'book', 'books', 'stationery', 'xerox', 'photocopy', 'printout', 'notebook', 'pen', 'pencil', 'geometry box', 'study material',
    // Certifications
    'certification', 'training', 'workshop', 'bootcamp', 'seminar', 'webinar', 'class',
    // Exam
    'exam', 'test', 'neet', 'jee', 'upsc', 'gre', 'gmat', 'ielts', 'toefl', 'sat'
  ],

  [ExpenseCategory.Personal]: [
    // Grooming
    'soap', 'shampoo', 'toothpaste', 'toothbrush', 'trimmer', 'laundry', 'dry cleaning', 'nail polish', 'haircut', 'hair cut', 'hair oil', 'hair color', 'barber', 'shave', 'salon', 'parlour', 'waxing', 'threading',
    'manicure', 'pedicure', 'facial', 'cleanup',
    // Skincare & Beauty
    'skincare', 'moisturizer', 'sunscreen', 'serum', 'face wash', 'makeup', 'cosmetics',
    'perfume', 'deodorant', 'beauty', 'nykaa', 'body lotion',
    // Fitness
    'gym', 'fitness', 'yoga', 'zumba', 'crossfit', 'workout', 'sports',
    'swimming', 'cycling', 'running', 'marathon',
    // Wellness
    'spa', 'massage', 'meditation', 'wellness', 'detox', 'ayurveda',
    // Subscriptions
    'membership', 'self-care', 'grooming kit', 'razor', 'supplement', 'protein'
  ],

  [ExpenseCategory.Other]: [
    // Gifts
    'gift', 'gift wrap', 'shagun', 'tip', 'cigarette', 'atm', 'present', 'gifting', 'birthday gift', 'anniversary gift', 'wedding gift',
    // Social
    'donation', 'charity', 'ngo', 'temple', 'church', 'mosque', 'offering', 'prasad',
    // Finance
    'loan', 'emi payment', 'credit card', 'fine', 'penalty', 'late fee', 'bank charge',
    // Legal & Admin
    'notary', 'stamp duty', 'registration', 'legal fee', 'advocate',
    // Misc
    'miscellaneous', 'other', 'misc', 'random', 'unknown', 'general', 'expense'
],
};

/** Say little about what was bought: "movie tickets", "car rent", "hospital bill". They count only if nothing else is known. */
const WEAK = new Set([
  'bill', 'ticket', 'booking', 'reservation', 'order', 'delivery', 'purchase', 'store', 'market', 'subscription', 'membership', 'pass', 'rent',
  'repair', 'maintenance', 'cleaning', 'recharge', 'insurance', 'fee', 'fees', 'fine', 'class', 'test', 'training', 'registration', 'event', 'show',
  'sat', 'emergency', 'general', 'expense', 'random', 'other'
]);

/** Words of their own, though one letter off a keyword (shave, kirana, honey). Shorter words are never taken for a typing mistake. */
const NO_MISTAKES = new Set(['share', 'kiran', 'money']);

/** Lower case words with one space around each, to compare whole words: "ac" is not in "pharmacy" */
const words = (text: string) => ` ${text.toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim()} `;

const keywords = Object.entries(categoryKeywords).flatMap(([category, list]) =>
  list.map(keyword => ({ keyword, words: words(keyword).trimEnd(), category: Number(category) as ExpenseCategory })));
const strong = keywords.filter(({ keyword }) => !WEAK.has(keyword));
const weak = keywords.filter(({ keyword }) => WEAK.has(keyword));

/** The same but for one wrong, missing or extra letter */
function oneOff(a: string, b: string): boolean {
  const shorter = Math.min(a.length, b.length);
  let start = 0, end = 0;
  while (start < shorter && a[start] === b[start]) start++;
  while (end < shorter - start && a.at(-1 - end) === b.at(-1 - end)) end++;
  return Math.max(a.length, b.length) - start - end < 2;
}

/** The keyword that ends last, as the last word says what it is: "airport cab", "gym shoes". Of two that end there, the longer one. */
function lastKeyword(text: string, list: typeof keywords): ExpenseCategory | undefined {
  let best = { end: -1, length: 0, category: undefined as ExpenseCategory | undefined };
  for (const { words, category } of list) {
    const start = Math.max(text.lastIndexOf(words + ' '), text.lastIndexOf(words + 's '));
    const end = start + words.length;
    if (start >= 0 && (end > best.end || end === best.end && words.length > best.length)) best = { end, length: words.length, category };
  }
  return best.category;
}

export function categorizeExpense(description: string): ExpenseCategory {
  // What comes after "to" or "at" matters less: "Uber to airport", "dinner at the hotel"
  const parts = words(description ?? '').split(/ (?:at|for|from|in|on|to|with)(?= )/);

  for (const list of [strong, weak]) {
    for (const part of parts) {
      const category = lastKeyword(part + ' ', list);
      if (category !== undefined) return category;
    }
  }

  for (const word of parts.join(' ').split(' ').filter(word => word.length > 4 && !NO_MISTAKES.has(word))) {
    const match = strong.find(({ keyword }) => oneOff(keyword, word));
    if (match) return match.category;
  }
  return ExpenseCategory.Uncategorized;
}
