# Look after the data

Values come from imports. People with the permission to edit correct them, and people with the permission to publish decide which new data count. [Operation](operation.md#permissions) has the permissions.

## Enter a value

Click a value on the page **Look up**, or a day of the forecast, and choose **Change**. When nothing is known, the form is open already.

<p>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="img/value-dark.webp">
  <img src="img/value-light.webp" width="480" alt="The dialog for the maximum temperature in July: the measured value, what stations nearby measured, and the form for a new value with its source, the reason and where it holds">
</picture>
</p>

- **Take it** copies the value of a station nearby.
- **Where is it from?** names the source. It has to allow storing the value and handing it on.
- **Where does it hold?** is the station, or a radius of 1 to 50 km around the place. With an elevation, an entry within a radius holds only for places within 300 m of that height. Without a station or forecast place there is only the radius.

An entry goes before every import, from the moment you enter it. When several hold at a place, the nearest counts, and of those the newest. An entry for a day expires with the day.

Nothing is ever changed or deleted. When there is an entry already, the page shows it, and **Replace** puts yours in its place. The old one stays in the history. **Take back** makes the import count again.

## Review entries

<p>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="img/entries-dark.webp">
  <img src="img/entries-light.webp" alt="The page Entries: a card asks whether an entry is still right, with the import back then, the entry and the new import, and below it the list of all entries">
</picture>
</p>

A new import can say something far from what the import said when you entered your value. Then **Entries** asks **Is the entry still right?**, and the navigation shows how many entries wait. The entry counts until somebody decides:

- **Take the import** takes the entry back.
- **Keep the entry** keeps it. The page asks again when the import changes once more.

Far means:

| Value | A month | A day |
|---|---|---|
| Maximum and minimum temperature | more than 3 °C | more than 3 °C |
| Days with rain | more than 15 % | |
| Probability of rain | | more than 40 % |
| Amount of rain | more than 50 mm | more than 20 mm |
| Sunshine a day | more than 2 h | |
| Strongest gust | | more than about 40 km/h |

The list below has the entries that count. **Past** has those that were taken back or expired. Both show the newest 200. Only people who may edit see who entered or decided something.

## New data

<p>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="img/sources-dark.webp">
  <img src="img/sources-light.webp" alt="The page Sources: two deliveries wait for a decision, and below them each source with its age, its license and its state">
</picture>
</p>

**Sources** says for everybody what counts now, how old it is and what was decided about the last deliveries.

The service checks and publishes **forecasts** itself. When one does not pass, it says **Last one rejected**, and the one before counts on. There is nothing to do: the next one comes in a few hours. **Overdue** means that the import does not run or the source is down.

**Measured days** need a person for the first delivery of a source only. The service publishes the next ones itself when they pass the checks, and otherwise a person decides, as below. Nobody can enter a value for a past day.

**Typical weather** waits for a person who may publish:

1. **Have it checked** takes over the delivery that has arrived and compares it with what counts now.
2. **Take a look** or **Check** shows the result. **Publish** makes it count for all answers at once.

<p>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="img/delivery-dark.webp">
  <img src="img/delivery-light.webp" alt="A stopped delivery: a map of the stations that changed a lot, and for one of them the days with rain by month, before and now">
</picture>
</p>

The service stops a delivery when a value changed a lot at more than 5 % of the stations, or when more than a fifth of its values is missing. A lot is what counts as far for a month above, on average over the year. For measured days it looks at the days that were there before, station by station and year by year. A lot is then on average more than 1 °C, 2 mm of rain or 5 cm of snow a day, or a fifth of the days missing. Look at the map and the months of some stations, which measured days do not have:

- **Reject the delivery** when the new values are wrong. The ones before count on.
- **Publish nevertheless** when they are right, such as after the source corrected its data.

Both ask for a reason, which stays in the history. Entries by hand stay in every case.
