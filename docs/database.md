# Using your own database

The panel keeps its data in a file, and that is enough for most people, also with several busy servers. If you already run PostgreSQL, MySQL or
MariaDB, the panel can keep its data there instead.

- [What to know first](#what-to-know-first)
- [Setting it up](#setting-it-up)
- [The address](#the-address)
- [Encryption](#encryption)
- [With Docker](#with-docker)
- [What happens to the data you have](#what-happens-to-the-data-you-have)
- [Going back, or to another database](#going-back-or-to-another-database)
- [Backups](#backups)
- [When the database is away](#when-the-database-is-away)
- [When the panel doesn't start](#when-the-panel-doesnt-start)

## What to know first

- **Whoever can write to this database controls the panel.** They could make themselves an owner, and an owner can run programs on the panel's
  computer. Give the panel a database and a user of its own, and don't let the internet reach it.
- **You still need the panel's data folder.** It has the keys to the passwords that the panel saved, the backups of your servers, and new versions
  of the panel.
- **One database is for one panel.** A second one that uses the same database doesn't start.
- **The tables are the panel's own.** They can change with every version. For your own programs, use [the API](api.md).
- **Nothing changes in the game.** The addon keeps its ranks and bans in files on the server, with or without this.

| | Oldest version |
|---|---|
| PostgreSQL | 14 |
| MySQL | 8.0 |
| MariaDB | 10.6 |

## Setting it up

1. Make a database and a user for the panel. With PostgreSQL:

   ```
   CREATE USER boxkeeper PASSWORD 'a long password';
   CREATE DATABASE boxkeeper OWNER boxkeeper ENCODING 'UTF8' TEMPLATE template0;
   ```

   With MySQL or MariaDB:

   ```
   CREATE DATABASE boxkeeper CHARACTER SET utf8mb4;
   CREATE USER 'boxkeeper'@'%' IDENTIFIED BY 'a long password';
   GRANT ALL PRIVILEGES ON boxkeeper.* TO 'boxkeeper'@'%';
   ```

2. Close the panel, and make a copy of its data folder.
3. Give the panel [the address](#the-address), and start it again. It makes its tables and [brings its data along](#what-happens-to-the-data-you-have).

**Panel settings** then shows which database the panel uses.

## The address

It looks like this, and starts with `postgres://`, `mysql://` or `mariadb://`:

```
postgres://boxkeeper:a-long-password@db.example.com:5432/boxkeeper
```

Put it into a file named `database.txt` in the panel's data folder:

- **Windows:** `boxkeeper-data\database.txt`, next to the program.
- **Linux service:** `/var/lib/boxkeeper/database.txt`. Only the panel should be able to read it:

  ```
  sudo nano /var/lib/boxkeeper/database.txt
  sudo chown boxkeeper: /var/lib/boxkeeper/database.txt
  sudo chmod 600 /var/lib/boxkeeper/database.txt
  ```

There are two other ways. If there is more than one address, the option counts, then the variable, then the file.

- The environment variable `BOXKEEPER_Database`, which suits Docker.
- The option `--Database`. Other people on the same computer can see the options of a program, so don't use it with a password there.

If the password has characters such as `@`, `/` or `#`, leave it out of the address and put it into the environment variable
`BOXKEEPER_DatabasePassword`. Or write them as in a web address, such as `%40` for `@`.

Don't use the address of a connection pooler such as PgBouncer. The panel needs a connection that stays its own, and never uses more than ten.

## Encryption

If the database is on another computer, add this to the end of the address. The connection is then encrypted, and the panel checks that it talks to
the right computer:

- PostgreSQL: `?sslmode=verify-full`
- MySQL and MariaDB: `?ssl-mode=VERIFY_IDENTITY`

If the database's certificate comes from an authority of your own, or from a host that has one, also give the panel that authority's certificate:
`&sslrootcert=/path/to/ca.pem` for PostgreSQL, and `&ssl-ca=/path/to/ca.pem` for the others.

Without this, the panel writes a warning in its log if the database seems to be on another network.

## With Docker

To add PostgreSQL to [compose.yml](../packaging/compose.yml), put this under `services`:

```
  database:
    image: postgres:19
    restart: unless-stopped
    environment:
      POSTGRES_USER: boxkeeper
      POSTGRES_PASSWORD: ${DATABASE_PASSWORD:?Set DATABASE_PASSWORD}
    volumes:
      - database:/var/lib/postgresql
```

Then add these two lines under `environment` of `boxkeeper`, and `database:` under `volumes` at the end:

```
      BOXKEEPER_Database: postgres://boxkeeper@database/boxkeeper
      BOXKEEPER_DatabasePassword: ${DATABASE_PASSWORD}
```

Other containers can only reach the database if they are in the same network.

## What happens to the data you have

At the first start with an empty database, the panel copies everything there, and says so where you started it. That takes a few seconds, or a few
minutes with a year of history from busy servers. It copies all of it or nothing. If something goes wrong, nothing has changed, and the next start tries
again.

Then it renames the old file to `boxkeeper-moved.db`. The panel doesn't use that any more. Delete it when you are sure that you don't need it, because
it has the same private data in it.

It also leaves a note in the data folder, `external-database.txt`. While that is there, the panel doesn't start without an address, so that it
can't come up with old bans, or empty, because an option got lost.

## Going back, or to another database

Start the panel once with `--CopyFrom` and the address of the database that has the data now. As an environment variable, that is
`BOXKEEPER_CopyFrom`, and `BOXKEEPER_CopyFromPassword` for the password.

- **Back to the file:** take away the address, and start the panel with `--CopyFrom`.
- **To another database:** change the address to the new one, and start the panel with `--CopyFrom` and the old one.

It only copies into a place without data. The old database is marked, so that no panel uses it by accident later. After the first start, you can take
`--CopyFrom` away. If it stays, nothing happens.

To use a marked database again as it was before you moved, remove the mark. In MySQL and MariaDB, write `` `key` `` in place of `"key"`:

```
DELETE FROM boxkeeper_settings WHERE "key" = 'moved.to';
```

## Backups

Back up the database, such as with `pg_dump` or `mysqldump`, and the panel's data folder at about the same time. If you lose the folder, the panel still
starts with the database, but you have to enter all passwords and webhooks again.

The panel's daily copies are only for its own file. When it updates itself, it doesn't make a copy of a database first, as it does with its own file. It doesn't have to: new versions
only add to the tables, so if one of them doesn't start, the one before it goes on with what is there.

## When the database is away

The panel and your servers keep running, for example while the database gets an update.

- Staff stay signed in. Bans, kicks and everything else on the servers still work, and so do the console, restarts and the schedule.
- Pages that need the database, such as the activity, say that it is away. What would have to be saved there can't be changed in that time.
- What happens on the servers meanwhile is added when the database is back.

The panel's log says when the database went away and when it is back.

## When the panel doesn't start

It waits up to a minute for the database, and then says why it closes. As a service or in Docker, it is started again by itself.

- **"can't reach the database":** check the name and the port, and whether the database lets other computers in.
- **"doesn't let the panel in":** the user, the password or the name of the database is wrong, or the user doesn't have all rights in that database. With
  PostgreSQL, make the user the owner of the database.
- **"can't trust the certificate":** the name in the address has to be the one in the certificate. If that comes from an authority of your own, see
  [encryption](#encryption).
- **"Another panel is using the database":** find the other one and close it. If the panel's computer broke down just now, it takes a minute until the
  database notices.
- **"the address of that is missing":** the panel's data is in a database, but no address was given. See [the address](#the-address).
- **"There is data of a panel in … and also in the file":** decide which one should count. The panel doesn't mix them.
