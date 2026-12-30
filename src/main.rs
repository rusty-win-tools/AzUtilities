#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod inventory;
mod resource_id;
mod views;

use anyhow::Result;
use inventory::{Dimension, Filter, Snapshot};
use pulse_ui::{self as p, eframe, egui::*};
use std::{path::PathBuf, sync::Arc, thread};

const NAV: [(&str, &str); 4] = [
    ("\u{e8fd}", "Inventory"),
    ("\u{e9d2}", "Breakdown"),
    ("\u{e71b}", "Resource ID"),
    ("\u{e756}", "Export query"),
];

enum Finished {
    Opened(String, Snapshot),
    Exported(usize),
}

struct Utilities {
    shell: p::Shell,
    tab: usize,
    snapshot: Option<Arc<Snapshot>>,
    file_name: String,
    filter: Filter,
    rows: Vec<usize>,
    selected: Option<usize>,
    grouping: Dimension,
    totals: Vec<(String, usize)>,
    revision: u64,
    id: String,
    subscription: String,
    limit: u32,
    job: Option<&'static str>,
    result: Arc<p::Latest<Result<Finished>>>,
    error: Option<String>,
}

impl Utilities {
    fn new(cc: &eframe::CreationContext<'_>, shell: p::Shell) -> Self {
        let mut app = Self {
            shell,
            tab: 0,
            snapshot: None,
            file_name: String::new(),
            filter: Filter::default(),
            rows: vec![],
            selected: None,
            grouping: Dimension::Kind,
            totals: vec![],
            revision: 0,
            id: String::new(),
            subscription: String::new(),
            limit: 1000,
            job: None,
            result: p::Latest::new(&cc.egui_ctx),
            error: None,
        };
        if let Some(path) = std::env::args_os().nth(1) {
            app.open(path.into());
        }
        app
    }

    fn run(
        &mut self,
        label: &'static str,
        work: impl FnOnce() -> Result<Finished> + Send + 'static,
    ) {
        if self.job.is_some() {
            self.shell.notice("Finish the current operation first.");
            return;
        }
        self.job = Some(label);
        self.error = None;
        let result = self.result.clone();
        thread::spawn(move || result.post(work()));
    }

    fn open(&mut self, path: PathBuf) {
        self.run("Reading inventory", move || {
            let name = path
                .file_name()
                .unwrap_or_default()
                .to_string_lossy()
                .into_owned();
            Ok(Finished::Opened(name, Snapshot::open(&path)?))
        });
    }

    fn pick(&mut self) {
        if let Some(path) = rfd::FileDialog::new()
            .add_filter("JSON", &["json"])
            .pick_file()
        {
            self.open(path);
        }
    }

    fn export(&mut self) {
        let Some(snapshot) = self.snapshot.clone() else {
            return;
        };
        if !self.rows.is_empty()
            && let Some(path) = rfd::FileDialog::new()
                .add_filter("JSON", &["json"])
                .set_file_name("inventory-selection.json")
                .save_file()
        {
            let rows = self.rows.clone();
            self.run("Saving selection", move || {
                inventory::export(&path, &snapshot, &rows)?;
                Ok(Finished::Exported(rows.len()))
            });
        }
    }

    fn refresh(&mut self) {
        let Some(snapshot) = &self.snapshot else {
            return;
        };
        self.rows = self.filter.apply(&snapshot.resources);
        self.selected = self.rows.first().copied();
        self.totals = self.grouping.counts(&snapshot.resources, &self.rows);
        self.revision += 1;
    }

    fn receive(&mut self) {
        let Some(done) = self.result.take() else {
            return;
        };
        self.job = None;
        match done {
            Ok(Finished::Opened(name, snapshot)) => {
                self.tab = 0;
                self.file_name = name;
                self.snapshot = Some(Arc::new(snapshot));
                self.filter = Filter::default();
                self.refresh();
            }
            Ok(Finished::Exported(count)) => self
                .shell
                .notice(format!("Saved {count} resources to a new JSON file.")),
            Err(e) => self.error = Some(format!("{e:#}")),
        }
    }
}

impl eframe::App for Utilities {
    fn update(&mut self, ctx: &Context, _frame: &mut eframe::Frame) {
        self.receive();
        let paths = p::dropped(ctx);
        if paths.len() > 1 {
            self.shell.notice("Drop one inventory at a time.");
        } else if let Some(path) = paths.into_iter().next() {
            self.open(path);
        }
        if self.job.is_none() {
            if ctx.input_mut(|i| i.consume_key(Modifiers::CTRL, Key::O)) {
                self.pick();
            } else if self.tab < 2 && ctx.input_mut(|i| i.consume_key(Modifiers::CTRL, Key::S)) {
                self.export();
            }
        }
        self.shell
            .nav(ctx, &mut self.tab, &NAV, "Ctrl+O   Open JSON");
        let t = self.shell.t;
        p::body(t).show(ctx, |ui| {
            if let Some(message) = self.job {
                ui.horizontal(|ui| {
                    ui.spinner();
                    ui.label(message);
                });
            }
            if let Some(err) = &self.error {
                let dismiss = ui
                    .horizontal_top(|ui| {
                        let dismiss = ui.button("Dismiss").clicked();
                        ui.add(Label::new(RichText::new(err).color(t.warning)).truncate())
                            .on_hover_text(err);
                        dismiss
                    })
                    .inner;
                if dismiss {
                    self.error = None;
                }
            }
            match self.tab {
                2 => self.inspect(ui),
                3 => self.builder(ui),
                _ => self.inventory(ui),
            }
        });
        self.shell.finish(ctx);
    }
}

fn main() {
    p::run("AzUtilities", Utilities::new)
}
