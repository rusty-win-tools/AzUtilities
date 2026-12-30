use super::*;
use resource_id::{ResourceId, graph_command};

fn field(ui: &mut Ui, shell: &mut p::Shell, label: &str, value: &str) {
    if value.is_empty() {
        return;
    }
    ui.horizontal(|ui| {
        let t = shell.t;
        let (rect, response) = ui.allocate_exact_size(vec2(88., p::CONTROL), Sense::hover());
        p::text(
            ui,
            rect,
            label,
            FontId::proportional(p::CAPTION),
            t.sub,
            Align::Min,
        );
        response.on_hover_text(label);
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
            if p::glyph_button(ui, "\u{e8c8}", &format!("Copy {label}")).clicked() {
                ui.ctx().copy_text(value.to_owned());
                shell.notice(format!("Copied {label}"));
            }
            ui.with_layout(Layout::left_to_right(Align::Center), |ui| {
                ui.add(Label::new(value).truncate()).on_hover_text(value);
            });
        });
    });
}

fn display(value: &str) -> &str {
    if value.is_empty() {
        "Not specified"
    } else {
        value
    }
}

impl Utilities {
    pub fn inventory(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        let title = if self.tab == 0 {
            "Resource inventory"
        } else {
            "Breakdown"
        };
        p::header(ui, title, |ui| {
            ui.add_enabled_ui(self.job.is_none(), |ui| {
                if p::primary(ui, t, "Open JSON").clicked() {
                    self.pick();
                }
                if self.snapshot.is_some() {
                    if ui
                        .add_enabled(!self.rows.is_empty(), Button::new("Export matches"))
                        .on_hover_text(
                            "Save matching resources and tags as a new JSON file (Ctrl+S)",
                        )
                        .clicked()
                    {
                        self.export();
                    }
                    if ui.button("Close file").clicked() {
                        self.snapshot = None;
                        self.file_name.clear();
                        self.filter = Filter::default();
                        self.rows.clear();
                        self.totals.clear();
                        self.selected = None;
                    }
                }
            });
        });
        let Some(snapshot) = self.snapshot.clone() else {
            p::empty(
                ui,
                t,
                "\u{e8b7}",
                "Drop an Azure inventory here",
                "Open a Resource Graph export, an ARM list response or JSON from az resource list. Review up to 25,000 resources in a UTF-8 file (16 MiB maximum).",
            );
            p::panel(ui, t, |ui| {
                ui.label(p::section("Need an export?"));
                ui.label("Prepare a read-only query for a subscription. You run it yourself in Azure CLI.");
                if ui.button("Create query").clicked() {
                    self.tab = 3;
                }
                ui.label(p::small(t,"No sign-in or cloud connection. The inventory stays in memory until you close or replace it."));
            });
            return;
        };
        let items = &snapshot.resources;
        let mut changed = false;
        ui.horizontal(|ui| {
            changed |= ui
                .toggle_value(&mut self.filter.untagged, "Untagged only")
                .changed();
            if snapshot.partial {
                ui.colored_label(t.warning, "Partial export")
                    .on_hover_text("The response indicates there may be additional pages.");
            }
            ui.add(Label::new(p::small(t, &self.file_name)).truncate())
                .on_hover_text(&self.file_name);
        });
        if let Some((_, value)) = &self.filter.scope
            && ui
                .horizontal(|ui| {
                    let remove = ui.button("Clear group").clicked();
                    ui.add(Label::new(display(value)).truncate())
                        .on_hover_text(display(value));
                    remove
                })
                .inner
        {
            self.filter.scope = None;
            changed = true;
        }
        let old = self.filter.query.clone();
        let count = format!("{} of {}", self.rows.len(), items.len());
        p::filter_bar(
            ui,
            t,
            &mut self.filter.query,
            "Find by name, type, tag=value, group or location",
            &count,
        );
        if changed || old != self.filter.query {
            self.refresh();
        }
        if self.rows.is_empty() {
            if items.is_empty() {
                ui.label("The file contains no resources. Try a different export.");
            } else {
                ui.label("No resources match the current filters.");
                if ui.button("Reset filters").clicked() {
                    self.filter = Filter::default();
                    self.refresh();
                }
            }
        } else if self.tab == 1 {
            self.breakdown(ui);
        } else {
            let width = ui.available_width() * 0.49;
            ui.horizontal_top(|ui| {
                ui.allocate_ui_with_layout(
                    vec2(width, ui.available_height()),
                    Layout::top_down(Align::Min),
                    |ui| {
                        ScrollArea::vertical()
                            .id_salt(("rows", self.revision))
                            .auto_shrink([false, false])
                            .show_rows(ui, 62., self.rows.len(), |ui, range| {
                                for &i in &self.rows[range] {
                                    let item = &items[i];
                                    let detail = format!(
                                        "{}  /  {}",
                                        item.kind.rsplit('/').next().unwrap_or_default(),
                                        display(&item.location)
                                    );
                                    if p::item(ui, t, &item.name, &detail, self.selected == Some(i))
                                        .on_hover_text(&item.id)
                                        .clicked()
                                    {
                                        self.selected = Some(i);
                                    }
                                }
                            });
                    },
                );
                if let Some(i) = self.selected {
                    let item = &items[i];
                    ui.vertical(|ui| {
                        ScrollArea::vertical()
                            .id_salt(("details", self.revision, i))
                            .show(ui, |ui| {
                                p::panel(ui, t, |ui| {
                                    ui.add(Label::new(p::section(&item.name)).truncate())
                                        .on_hover_text(&item.name);
                                    if ui.button("Inspect resource ID").clicked() {
                                        self.id.clone_from(&item.id);
                                        self.tab = 2;
                                    }
                                    field(ui, &mut self.shell, "Type", &item.kind);
                                    field(ui, &mut self.shell, "Group", &item.resource_group);
                                    field(ui, &mut self.shell, "Location", &item.location);
                                    field(
                                        ui,
                                        &mut self.shell,
                                        "Subscription",
                                        &item.subscription_id,
                                    );
                                    field(ui, &mut self.shell, "ID", &item.id);
                                    ui.separator();
                                    ui.label(p::section(format!("Tags ({})", item.tags.len())));
                                    if item.tags.is_empty() {
                                        ui.label(p::small(t, "No tags in this export."));
                                    }
                                    for (k, v) in &item.tags {
                                        if v.is_empty() {
                                            ui.label(format!("{k} (empty)"));
                                        } else {
                                            field(ui, &mut self.shell, k, v);
                                        }
                                    }
                                });
                            });
                    });
                }
            });
        }
    }

    fn breakdown(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        let before = self.grouping;
        ui.horizontal_wrapped(|ui| {
            for (group, name) in [
                (Dimension::Kind, "Type"),
                (Dimension::Location, "Region"),
                (Dimension::ResourceGroup, "Group name"),
                (Dimension::Subscription, "Subscription"),
            ] {
                ui.selectable_value(&mut self.grouping, group, name);
            }
        });
        if before != self.grouping {
            self.refresh();
        }
        ui.label(p::small(t,"Select a row to filter the inventory. Counts reflect this file and your current filters."));
        let mut pick = None;
        ScrollArea::vertical()
            .id_salt(("totals", self.revision))
            .show_rows(ui, p::ROW, self.totals.len(), |ui, range| {
                for (value, count) in &self.totals[range] {
                    let pct = format!("{:.1}%", *count as f64 * 100. / self.rows.len() as f64);
                    let cells = [
                        (display(value), 0.7, Align::Min),
                        (&count.to_string(), 0.15, Align::Max),
                        (&pct, 0.15, Align::Max),
                    ];
                    if p::row(ui, t, &cells, false, false)
                        .on_hover_text(display(value))
                        .clicked()
                    {
                        pick = Some(value.clone());
                    }
                }
            });
        if let Some(value) = pick {
            self.filter.scope = Some((self.grouping, value));
            self.tab = 0;
            self.refresh();
        }
    }

    pub fn inspect(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        p::header(ui, "Resource ID", |ui| {
            if ui.button("Clear").clicked() {
                self.id.clear();
            }
            if self.snapshot.is_some() && ui.button("Inventory").clicked() {
                self.tab = 0;
            }
        });
        ScrollArea::vertical().id_salt("inspect").show(ui, |ui| {
            p::panel(ui, t, |ui| {
                ui.label(p::section("Azure resource path"));
                ui.add(
                    TextEdit::multiline(&mut self.id)
                        .hint_text("/subscriptions/.../resourceGroups/.../providers/...")
                        .desired_width(f32::INFINITY)
                        .desired_rows(3)
                        .char_limit(4096)
                        .font(TextStyle::Monospace),
                );
                ui.label(p::small(
                    t,
                    "Paste an ID, not a portal URL. Only the path structure is checked.",
                ));
            });
            if self.id.trim().is_empty() {
                return;
            }
            match ResourceId::parse(&self.id) {
                Err(err) => {
                    ui.colored_label(t.warning, err);
                }
                Ok(parsed) => {
                    let mut parent = None;
                    p::panel(ui, t, |ui| {
                        ui.label(p::section("Components"));
                        for (key, val) in [
                            ("Name", parsed.name),
                            ("Type", parsed.kind.as_str()),
                            ("Provider", parsed.provider),
                            ("Group", parsed.group),
                            ("Subscription", parsed.subscription),
                            ("Parent", parsed.parent),
                            ("Full ID", parsed.id),
                        ] {
                            field(ui, &mut self.shell, key, val);
                        }
                        ui.horizontal_wrapped(|ui| {
                            if !parsed.parent.is_empty() && ui.button("Inspect parent").clicked() {
                                parent = Some(parsed.parent.to_owned());
                            }
                            if !parsed.subscription.is_empty()
                                && ui.button("Use subscription in query").clicked()
                            {
                                self.subscription = parsed.subscription.to_owned();
                                self.tab = 3;
                            }
                        });
                    });
                    if let Some(value) = parent {
                        self.id = value;
                    }
                }
            }
        });
    }

    pub fn builder(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        p::header(ui, "Export query", |ui| {
            if ui.button("Clear").clicked() {
                self.subscription.clear();
            }
            p::badge(ui, t, "Copy only");
        });
        ScrollArea::vertical().id_salt("query").show(ui, |ui| {
            p::panel(ui, t, |ui| {
                ui.label(p::section("Azure Resource Graph"));
                ui.label("Prepare a read-only command for one subscription. Run it yourself in Azure CLI.");
                ui.label(p::small(t, "Subscription ID"));
                ui.add(
                    TextEdit::singleline(&mut self.subscription)
                        .desired_width(f32::INFINITY)
                        .char_limit(256)
                        .hint_text("00000000-0000-0000-0000-000000000000")
                );
                ui.horizontal(|ui| {
                    ui.label("Page size");
                    ui.add(DragValue::new(&mut self.limit).range(1..=1000));
                    ui.label(p::small(t,"Up to 1,000 records"));
                });
                match graph_command(&self.subscription,self.limit) {
                    Ok(command)=>{
                        ui.add(Label::new(RichText::new(&command).monospace()).wrap().selectable(true));
                        if p::primary(ui,t,"Copy command").clicked() {
                            ui.ctx().copy_text(command);
                            self.shell.notice("Copied the query. No command was run.");
                        }
                    }
                    Err(err)=>{ui.colored_label(if self.subscription.is_empty(){t.sub}else{t.warning},err);}
                }
            });
            p::panel(ui, t, |ui| {
                ui.label(p::section("Open the results"));
                ui.label("1. Sign in to Azure CLI with read access and the resource-graph extension.");
                ui.label("2. Review and run the command. Save the full response as UTF-8 JSON.");
                ui.label("3. Drop the file here or press Ctrl+O. One page may not be the full inventory.");
            });
        });
    }
}
