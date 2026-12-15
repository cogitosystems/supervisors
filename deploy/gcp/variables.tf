# The template's inputs (feature 0051 R20). See README.md.

variable "project" {
  description = "The group's project id (ADR-0069): everything the supervisor makes and acts on is in it. Gcp:Project."
  type        = string
}

variable "region" {
  description = "The region the supervisor runs in, as europe-west6. Its harnesses' regions are its settings' environments, which needn't include it."
  type        = string
}

variable "supervisor_version" {
  description = "The supervisor's version: the tag of ghcr.io/cogitosystems/supervisor-gcp to run."
  type        = string
}

variable "connection_key" {
  description = "The connection key the web app showed when the supervisor was added: needed only for its first deploy, or a new key. Read only while the store holds no connection (ADR-0023)."
  type        = string
  default     = ""
  sensitive   = true
}

variable "settings_file" {
  description = "The supervisor's appsettings.json, its environments and their sizes, as a path from this folder."
  type        = string
  default     = "appsettings.json"
}

variable "store_name" {
  description = "What the supervisor's secrets begin with (StoreName): 1 to 24 lower-case letters, digits and single hyphens, not harness."
  type        = string
  default     = "supervisor"

  validation {
    condition     = can(regex("^[a-z0-9]+(-[a-z0-9]+)*$", var.store_name)) && length(var.store_name) <= 24 && var.store_name != "harness" && !startswith("cogito-supervisor-settings", "${var.store_name}-")
    error_message = "store_name is 1 to 24 lower-case letters, digits and single hyphens, not harness, and not cogito or cogito-supervisor, whose entries the template's own secrets would be."
  }
}

variable "supervisor_name" {
  description = "What the web app calls the supervisor, sent once when it enrols (ADR-0067); empty: its store name."
  type        = string
  default     = ""
}

variable "image" {
  description = "The image to run, without its tag, as Artifact Registry's remote repository of ghcr.io names it; a fork publishes its own (ADR-0025)."
  type        = string
  default     = "cogitosystems/supervisor-gcp"
}
