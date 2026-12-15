using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.Core;
using Amazon.Lambda.Model;
using Newtonsoft.Json;
using ScanPay.Account.Model;
using ScanPay.DataModel.Model;
using ScanPay.Organization.Model;
using ScanPay.Payment.Model;
using ScanPay.Processor.Model;
using ScanPay.PromoCode.Model;
using ScanPay.Queue.Model;
using ScanPay.Subscription.Model;
using ScanPay.Utility.Model;
using ScanPay.Wallet.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static ScanPay.Utility.Model.ResponseStatusException;

namespace ScanPay.SubscriptionService
{
    public class SubscriptionManager : BaseService
    {
        protected string _accountID = "";

        protected SubscriptionManager()
          : base()
        {
        }

        public SubscriptionManager(string accountID, ILambdaContext context)
         : base(context)
        {
            _accountID = accountID;
        }
        public static async Task CancelSubscriptionAsync(
            string accountID,
            ILambdaContext context)
        {
            try
            {
                if (FormatValue.EmptyValue(accountID))
                    return;

                AccountDb dbAccount =
                    await DbCRUD<AccountDb>.ReadAsync(accountID, context);

                if (FormatValue.IsNull(dbAccount) ||
                    FormatValue.IsNull(dbAccount.SubscriptionInfo))
                {
                    return;
                }

                SubscriptionInfo subscriptionInfo =
                    dbAccount.SubscriptionInfo;

                string billingID =
                    subscriptionInfo.BillingID;

                if (FormatValue.NotEmptyValue(billingID))
                {
                    SchedulePaymentDb dbSchedulePayment =
                        await DbCRUD<SchedulePaymentDb>.ReadAsync(
                            billingID,
                            context);

                    if (FormatValue.NotNull(dbSchedulePayment))
                    {
                        if (FormatValue.NotEmptyValue(dbSchedulePayment.NextDuePaymentID))
                        {
                            SchedulePaymentTransactionDb dbPaymentTransaction =
                                await DbCRUD<SchedulePaymentTransactionDb>.ReadAsync(
                                    dbSchedulePayment.NextDuePaymentID,
                                    context);

                            if (FormatValue.NotNull(dbPaymentTransaction))
                            {
                                await DbCRUD<SchedulePaymentTransactionDb>.UpdateAsync(
                                    dbSchedulePayment.NextDuePaymentID,
                                    context,
                                    put: () => new SchedulePaymentTransactionDb
                                    {
                                        StatusState =
                                            StatusStateType.StatusToString(
                                                StatusStateType.Type.Canceled),

                                        StatusReason =
                                            "Subscription canceled.",

                                        LastUpdate =
                                            DefaultValue.UtcNow()
                                    });
                            }
                        }

                        await DbCRUD<SchedulePaymentDb>.UpdateAsync(
                            billingID,
                            context,
                            put: () => new SchedulePaymentDb
                            {
                                StatusState =
                                    StatusStateType.StatusToString(
                                        StatusStateType.Type.Canceled),

                                LastUpdate =
                                    DefaultValue.UtcNow()
                            });
                    }
                }

                subscriptionInfo.BillingID = "";
                subscriptionInfo.BillingCycle =
                    RecurringFrequency.FrequencyToString(
                        RecurringFrequency.Frequency.Monthly);

                subscriptionInfo.Subscription =
                    SubscriptionType.TypeToString(
                        SubscriptionType.Type.Start);

                subscriptionInfo.SubscriptionStatus =
                    StatusStateType.StatusToString(
                        StatusStateType.Type.Canceled);

                await DbCRUD<AccountDb>.UpdateAsync(
                    accountID,
                    context,
                    put: () => new AccountDb
                    {
                        SubscriptionInfo = subscriptionInfo,
                        SubscriptionPromoCode = null,
                        LastUpdate = DefaultValue.UtcNow()
                    });
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error(
                    "SubscriptionManager::CancelSubscriptionAsync",
                    ex,
                    context);

                throw;
            }
        }

        protected static async Task<string> ScheduleSubscriptionPaymentExists(string accountID, ILambdaContext context)
        {
            string billingID = "";
            try
            {
                var attrValues = new Dictionary<string, AttributeValue>();
                attrValues.Add(":v_AccountID", new AttributeValue(accountID));

                QueryRequest request = new QueryRequest()
                {
                    TableName = "SchedulePayment",
                    IndexName = "PayerAccountID-index",
                    KeyConditionExpression = "PayerAccountID = :v_AccountID",
                    ExpressionAttributeValues = attrValues
                };

                IAsyncEnumerable<SchedulePaymentDb> dbPayments = DbCRUD<SchedulePaymentDb>.QueryAsync(request, context);
                if (FormatValue.NotNull(dbPayments))
                {
                    await foreach (SchedulePaymentDb dbPayment in dbPayments)
                    {
                        if (SchedulePaymentType.StringToType(dbPayment.ScheduleType) == SchedulePaymentType.Type.Subscription)
                        {
                            billingID = dbPayment.SchedulePaymentID;
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ScheduleSubscriptionPaymentExists", ex, context);
                throw;
            }
            return billingID;
        }

        protected static async Task<string> ScheduleSubscriptionBillingAsync(string accountID, SubscriptionInfo newSubscriptionInfo, string description, ILambdaContext context)
        {
            string billingID = "";
            try
            {
                Logger.LogLine($"ScheduleSubscriptionBillingAsync for AccountID: {accountID}, Subscription: {newSubscriptionInfo.Subscription}, BillingCycle: {newSubscriptionInfo.BillingCycle}", context);
                if (FormatValue.NotEmptyValue(accountID))
                {
                    billingID = await ScheduleSubscriptionPaymentExists(accountID, context);
                    if (FormatValue.EmptyValue(billingID))
                    {
                        SubscriptionPlan newPlan = SubscriptionPlan.GetPlan(accountID, newSubscriptionInfo, context);
                        if (FormatValue.NotNull(newPlan))
                        {
                            DateTime now = DateTime.UtcNow;

                            // get payment from wallet
                            GetWalletContent getWalletContent = new GetWalletContent()
                            {
                                GetBankAccounts = true,
                                GetChargeCards = true
                            };

                            MyWallet wallet = await WalletOperation.GetWalletAsync(accountID, getWalletContent, context);
                            if (FormatValue.NotNull(wallet))
                            {
                                WalletPaymentSource defaultPaymentSource = wallet.DefaultPaymentSource;

                                if (FormatValue.IsNull(defaultPaymentSource) ||
                                    FormatValue.EmptyValue(defaultPaymentSource.PaymentSourceID))
                                {
                                    throw ResponseStatusFactory.BadRequest(
                                        $"Default payment source is required before scheduling subscription billing for account {accountID}.");
                                }

                                // payer = org and payee = GiveAnywhere
                                SchedulePayment schedulePayment = new SchedulePayment()
                                {
                                    Amount = await newPlan.GetPriceAsync(),
                                    Frequency = newSubscriptionInfo.BillingCycle,
                                    AppName = GetAliasApp(context),
                                    Description = description,
                                    PayerAccountID = accountID,
                                    PayeeAccountID = AppConfigSettings.MASTER_ACCOUNT_ID,
                                    EndDate = now.AddYears(100),
                                    Runway = GetAlias(context),
                                    ScheduleType = SchedulePaymentType.TypeToString(SchedulePaymentType.Type.Subscription),
                                    StartDate = now,
                                    TargetSourceName = newSubscriptionInfo.Subscription,
                                    TargetSourceType = TransactionType.TypeToString(TransactionType.Type.Subscription),
                                    TargetSourceID = await newPlan.GetSubscriptionIDAsync(),
                                    PaymentSourceID = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceID : "",
                                    PaymentSourceType = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceType : "",
                                    PaymentSourceName = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceName : ""
                                };

                                CreateSchedulePaymentRequest createSchedulePaymentRequest = new CreateSchedulePaymentRequest()
                                {
                                    AccountID = accountID,
                                    SchedulePayment = schedulePayment
                                };

                                Logger.LogLine($"Invoking scanpay_create_schedule_payment with payload: {JsonConvert.SerializeObject(createSchedulePaymentRequest)}", context);

                                InvokeResponse response = await InvokeAsync("scanpay_create_schedule_payment", JsonConvert.SerializeObject(createSchedulePaymentRequest), context);
                                string createSchedulePaymentResponseJson = MemoryStreamToString(response.Payload);
                                if (FormatValue.NotEmptyValue(createSchedulePaymentResponseJson))
                                {
                                    CreateSchedulePaymentResponse createSchedulePaymentResponse = JsonConvert.DeserializeObject<CreateSchedulePaymentResponse>(createSchedulePaymentResponseJson);
                                    if (FormatValue.NotNull(createSchedulePaymentResponse))
                                    {
                                        billingID = createSchedulePaymentResponse.SchedulePaymentID;

                                        // update dbase w/ billing id
                                        if (FormatValue.NotEmptyValue(billingID))
                                        {
                                            AccountDb dbAccount = await DbCRUD<AccountDb>.ReadAsync(accountID, context);
                                            if (FormatValue.NotNull(dbAccount))
                                            {
                                                SubscriptionInfo subscriptionInfo = new SubscriptionInfo()
                                                {
                                                    BillingCycle = newSubscriptionInfo.BillingCycle,
                                                    Subscription = newSubscriptionInfo.Subscription,
                                                    BillingID = billingID,
                                                    SubscriptionStatus = StatusStateType.StatusToString(StatusStateType.Type.Scheduled)
                                                };

                                                await DbCRUD<AccountDb>.UpdateAsync(accountID, context, put: () => new AccountDb
                                                {
                                                    SubscriptionInfo = subscriptionInfo,
                                                    LastUpdate = DefaultValue.UtcNow()
                                                });
                                            }
                                        }
                                    }
                                }
                                else
                                {
                                    // failed to schedule
                                    // sets subscription back to free and monthly
                                    SubscriptionInfo subscriptionInfo = new SubscriptionInfo()
                                    {
                                        TargetBillingCycle = newSubscriptionInfo.BillingCycle,
                                        TargetSubscription = newSubscriptionInfo.Subscription,
                                        SubscriptionStatus = StatusStateType.StatusToString(StatusStateType.Type.ScheduleFailed),
                                    };

                                    await DbCRUD<AccountDb>.UpdateAsync(accountID, context, put: () => new AccountDb
                                    {
                                        SubscriptionInfo = subscriptionInfo,
                                        RequireAction = RequireActionType.TypeToString(RequireActionType.Type.FailedSchedulePayment),
                                        LastUpdate = DefaultValue.UtcNow()
                                    });
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ScheduleSubscriptionBillingAsync", ex, context);
                throw;
            }

            return billingID;
        }

        public static async Task<string> ProcessCreateSubscriptionAsync(SubscriptionPayload subscriptionPayload, ILambdaContext context)
        {
            string billingID = "";
            try
            {
                if (FormatValue.NotNull(subscriptionPayload))
                {
                    if (FormatValue.NotEmptyValue(subscriptionPayload.AccountID))
                    {
                        SubscriptionPromoCode subPromoCode = null;

                        SubscriptionInfo info = new SubscriptionInfo()
                        {
                            BillingCycle = subscriptionPayload.BillingCycle,
                            Subscription = subscriptionPayload.Subscription
                        };

                        if (SubscriptionType.StringToType(subscriptionPayload.Subscription) != SubscriptionType.Type.Start)
                        {
                            // schedule the payment 
                            billingID = await ScheduleSubscriptionBillingAsync(subscriptionPayload.AccountID, info,
                                $"{await OrganizationOperation.GetOrganizationDisplayNameAsync(subscriptionPayload.AccountID, context)}: Billing ({subscriptionPayload.BillingCycle}) for subscription {subscriptionPayload.Subscription}", context);

                            info.BillingID = billingID;

                            // does it have a promo code
                            if (FormatValue.NotEmptyValue(subscriptionPayload.PromoCode))
                            {
                                subPromoCode = await PromoCodeOperation.GetSubscriptionPromoCodeAsync(subscriptionPayload.PromoCode, context);
                                await PromoCodeOperation.ApplyPromoCodeAsync(AppConfigSettings.MASTER_ACCOUNT_ID, subscriptionPayload.PromoCode, context);
                            }
                        }

                        // write to db
                        await DbCRUD<AccountDb>.UpdateAsync(subscriptionPayload.AccountID, context, put: () => new AccountDb
                        {
                            SubscriptionInfo = info,
                            SubscriptionPromoCode = subPromoCode,
                            LastUpdate = DefaultValue.UtcNow()
                        });
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ProcessCreateSubscriptionAsync", ex, context);
                throw;
            }

            return billingID;
        }

        public static async Task UpdateSubscriptionAsync(string accountID, SubscriptionInfo newSubscriptionInfo, string promoCode, ILambdaContext context)
        {
            try
            {
                if (FormatValue.IsNull(newSubscriptionInfo))
                {
                    throw ResponseStatusFactory.BadRequest($"No new subscription information provided!");
                }

                if (!await IsUpgradeSubscriptionAsync(accountID, newSubscriptionInfo, context))
                {
                    throw ResponseStatusFactory.Forbidden($"Downgrade a subscription is not allowed!");
                }

                SubscriptionPlan currentPlan = await SubscriptionPlan.GetPlanAsync(accountID, context);
                if (FormatValue.NotNull(currentPlan))
                {
                    SubscriptionInfo currentSubscriptionInfo = await currentPlan.GetSubscriptionInfoAsync();
                    if (FormatValue.NotNull(currentSubscriptionInfo))
                    {
                        newSubscriptionInfo.BillingCycle = newSubscriptionInfo.BillingCycle.ToLower();
                        newSubscriptionInfo.Subscription = newSubscriptionInfo.Subscription.ToLower();

                        if (FormatValue.IsEqual(currentSubscriptionInfo.Subscription, newSubscriptionInfo.Subscription))
                        {
                            throw ResponseStatusFactory.Conflict($"Cannot upgrade to the same subscription - {newSubscriptionInfo.Subscription}!");
                        }

                        // handle subscription upgrade 
                        UpdateSubscriptionPayload data = new UpdateSubscriptionPayload()
                        {
                            AccountID = accountID,
                            CurrentSubscriptionInfo = currentSubscriptionInfo,
                            NewSubscriptionInfo = newSubscriptionInfo,
                            PromoCode = promoCode
                        };
#if true
                        await ProcessUpdateSubscriptionAsync(data, context);
#else
                    // put on queue for processing
                    QueuePayload payload = new QueuePayload()
                    {
                        QueueName = QueueName.NameToString(QueueName.Name.ProcessPayment),
                        AppName = AWSBaseClass.GetAliasApp(context),
                        Runway = AWSBaseClass.GetAlias(context),
                        Data = JsonConvert.SerializeObject(data),
                        Type = PayloadType.TypeToString(PayloadType.Type.ProcessUpdateSubscription)
                    };

                    await QueueHandling.PutOnQueueAsync(QueueName.Name.ProcessPayment, payload, context);
#endif
                    }
                    else
                    {
                        throw ResponseStatusFactory.Failed($"Account has no subscription info!");
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::UpdateSubscriptionAsync", ex, context);
                throw;
            }
        }

        public static async Task<bool> IsUpgradeSubscriptionAsync(string accountID, SubscriptionInfo newSubscriptionInfo, ILambdaContext context)
        {
            bool isUpgrade = false;

            if (FormatValue.NotEmptyValue(accountID))
            {
                SubscriptionPlan currentPlan = await SubscriptionPlan.GetPlanAsync(accountID, context);
                SubscriptionPlan newPlan = SubscriptionPlan.GetPlan(accountID, newSubscriptionInfo, context);
                if (FormatValue.NotNull(currentPlan))
                {
                    if (FormatValue.NotNull(newPlan))
                    {
                        decimal newPrice = await newPlan.GetPriceAsync();
                        decimal currentPrice = await currentPlan.GetPriceAsync();

                        if (FormatValue.NotEqual(currentPlan.GetBillingCycle(), newPlan.GetBillingCycle()))
                        {
                            // what is the billing cycle for the new subscription
                            if (RecurringFrequency.StringToFrequency(newSubscriptionInfo.BillingCycle) == RecurringFrequency.Frequency.Monthly)
                            {
                                // upgrading from annually to monthly
                                currentPrice = currentPrice / 12;

                            }
                            else
                            {
                                // upgrading from monthly to annually
                                currentPrice = currentPrice * 12;
                            }
                        }

                        Logger.LogLine($"New Price: {newPrice} Current Price: {currentPrice}", context);
                        if (newPrice > currentPrice)
                        {
                            Logger.LogLine($"upgradable", context);
                            // upgrade
                            isUpgrade = true;
                        }

                    }
                }
            }

            return isUpgrade;
        }

        public static async Task ChargeBillingAsync(string billingID, string organizationID, decimal amount, string description, string promoCode, ILambdaContext context)
        {
            try
            {
                AccountDb dbAccount = await DbCRUD<AccountDb>.ReadAsync(organizationID, context);
                if (FormatValue.NotNull(dbAccount))
                {
                    decimal discountAmount = 0;
                    // account for promo discount 
                    SubscriptionPromoCode subPromoCode = dbAccount.SubscriptionPromoCode;
                    if (FormatValue.IsNull(subPromoCode))
                    {
                        if (FormatValue.NotEmptyValue(promoCode))
                        {
                            subPromoCode = await PromoCodeOperation.GetSubscriptionPromoCodeAsync(promoCode, context);
                        }
                    }
                    else
                    {
                        if ((StatusStateType.StringToStatus(subPromoCode.StatusState) == StatusStateType.Type.Unused) ||
                            (StatusStateType.StringToStatus(subPromoCode.StatusState) == StatusStateType.Type.Active))
                        {
                            // compute discount amount 
                            discountAmount = await PromoCodeOperation.GetPromoCodeDiscountAsync(organizationID, promoCode, amount, context);
                        }
                    }

                    GetWalletContent getWalletContent = new GetWalletContent()
                    {
                        GetChargeCards = true,
                        GetBankAccounts = true
                    };

                    MyWallet myWallet = await WalletOperation.GetWalletAsync(organizationID, getWalletContent, context);
                    if (FormatValue.NotNull(myWallet))
                    {
                        WalletPaymentSource defaultPaymentSource = myWallet.DefaultPaymentSource;
                        if (FormatValue.NotNull(defaultPaymentSource))
                        {
                            OneTimePayRequest paymentRequest = new OneTimePayRequest()
                            {
                                AccountID = AppConfigSettings.MASTER_ACCOUNT_ID,
                                Amount = amount - discountAmount,
                                PayerEmail = await AccountOperation.GetEmailAsync(organizationID, context),
                                PayerAccountID = organizationID,
                                PayerName = await OrganizationOperation.GetOrganizationDisplayNameAsync(organizationID, context),
                                PaymentSourceType = defaultPaymentSource.PaymentSourceType,
                                PaymentSourceID = defaultPaymentSource.PaymentSourceID,
                                TransactionType = (int)TransactionType.Type.Bill,
                                TransactionTypeID = billingID
                            };

                            InvokeResponse response = await InvokeAsync("scanpay_one_time_pay", JsonConvert.SerializeObject(paymentRequest), context);
                            if (FormatValue.NotNull(response))
                            {
                                string transactionResultJson = MemoryStreamToString(response.Payload);
                                if (FormatValue.NotEmptyValue(transactionResultJson))
                                {
                                    TransactionResult transactionResult = JsonConvert.DeserializeObject<TransactionResult>(transactionResultJson);
                                    if (FormatValue.NotNull(transactionResult))
                                    {
                                        if (FormatValue.NotNull(subPromoCode))
                                        {
                                            subPromoCode.DiscountClaimed += discountAmount;
                                            subPromoCode.UsedCount += 1;
                                            subPromoCode.UseStartDate = DefaultValue.UtcNow();
                                            if (subPromoCode.UsedCount <= subPromoCode.CodeAttributes.Count)
                                            {
                                                subPromoCode.StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active);
                                            }
                                            else
                                            {
                                                subPromoCode.UseEndDate = DefaultValue.UtcNow();
                                                subPromoCode.StatusState = StatusStateType.StatusToString(StatusStateType.Type.Used);
                                            }

                                            // update database
                                            await DbCRUD<AccountDb>.UpdateAsync(organizationID, context, put: () => new AccountDb
                                            {
                                                SubscriptionPromoCode = FormatValue.NotNull(subPromoCode) ? subPromoCode : dbAccount.SubscriptionPromoCode,
                                                LastUpdate = DefaultValue.UtcNow()

                                            });
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ChargeBillingAsync", ex, context);
                throw;
            }
        }

        protected static async Task UpdateSubscriptionInfoAsync(string accountID, SubscriptionInfo currentSubscriptionInfo, SubscriptionInfo newSubscriptionInfo, string promoCode, ILambdaContext context)
        {
            AccountDb dbAccount = await DbCRUD<AccountDb>.ReadAsync(accountID, context);
            if (FormatValue.NotNull(dbAccount))
            {
                if (FormatValue.NotEmptyValue(currentSubscriptionInfo.BillingID))
                {
                    // if there is a billing id - reuse it
                    newSubscriptionInfo.BillingID = currentSubscriptionInfo.BillingID;
                }

                SubscriptionPromoCode subPromoCode = null;
                if (FormatValue.NotEmptyValue(promoCode))
                {
                    subPromoCode = await PromoCodeOperation.GetSubscriptionPromoCodeAsync(promoCode, context);
                }

                newSubscriptionInfo.LastUpdate = DefaultValue.UtcNow();
                newSubscriptionInfo.CreateDate = currentSubscriptionInfo.CreateDate;
                newSubscriptionInfo.SubscriptionStatus = StatusStateType.StatusToString(StatusStateType.Type.Upgraded);

                await DbCRUD<AccountDb>.UpdateAsync(accountID, context, put: () => new AccountDb
                {
                    SubscriptionInfo = newSubscriptionInfo,
                    SubscriptionPromoCode = FormatValue.NotNull(subPromoCode) ? subPromoCode : dbAccount.SubscriptionPromoCode,
                    LastUpdate = DefaultValue.UtcNow()
                });

#if false
                // kick-off free trial
                FreeTrial freeTrail = new FreeTrial()
                {
                    StatusState = StatusStateType.StatusToString(StatusStateType.Type.Upgraded),
                    UpgradeDate = DateTime.UtcNow,
                    Upgraded = true,
                    UpgradeToSubscription = newSubscriptionInfo.Subscription
                };

                await SubscriptionOperation.UpdateFreeTrialAsync(accountID, freeTrail, context);
#endif
            }
        }

        protected static async Task UpdatePaymentSourceInfoAsync(string accountID, string schedulePaymentID, ILambdaContext context)
        {
            // update payment source as user could have change it.
            // get payment from wallet
            GetWalletContent getWalletContent = new GetWalletContent()
            {
                GetBankAccounts = true,
                GetChargeCards = true
            };

            MyWallet wallet = await WalletOperation.GetWalletAsync(accountID, getWalletContent, context);
            if (FormatValue.NotNull(wallet))
            {
                WalletPaymentSource defaultPaymentSource = wallet.DefaultPaymentSource;
                if (FormatValue.NotNull(defaultPaymentSource))
                {
                    SchedulePaymentDb dbSchedulePayment = await DbCRUD<SchedulePaymentDb>.ReadAsync(schedulePaymentID, context);
                    if (FormatValue.NotNull(dbSchedulePayment))
                    {
                        // update transaction 
                        await DbCRUD<SchedulePaymentTransactionDb>.UpdateAsync(dbSchedulePayment.NextDuePaymentID, context, put: () => new SchedulePaymentTransactionDb
                        {
                            PaymentSourceID = defaultPaymentSource.PaymentSourceID,
                            PaymentSourceType = defaultPaymentSource.PaymentSourceType,
                            PaymentSourceName = defaultPaymentSource.PaymentSourceName,
                            LastUpdate = DefaultValue.UtcNow()
                        });

                        await DbCRUD<SchedulePaymentDb>.UpdateAsync(schedulePaymentID, context, put: () => new SchedulePaymentDb
                        {
                            PaymentSourceID = defaultPaymentSource.PaymentSourceID,
                            PaymentSourceType = defaultPaymentSource.PaymentSourceType,
                            PaymentSourceName = defaultPaymentSource.PaymentSourceName,
                            LastUpdate = DefaultValue.UtcNow()
                        });
                    }
                }
            }
        }

        protected static async Task<string> UpgradeFromFreeSubscriptionAsync(UpdateSubscriptionPayload subscriptionPayload, ILambdaContext context)
        {
            string billingID = "";

            try
            {
                // upgrading from free subscription - new and cancelled
                if (FormatValue.EmptyValue(subscriptionPayload.CurrentSubscriptionInfo.BillingID))
                {
                    // just start billing for this base on billing cycle selected for the new subscription 
                    string description = $"Billing({subscriptionPayload.NewSubscriptionInfo.BillingCycle}) for upgrading from {subscriptionPayload.CurrentSubscriptionInfo.Subscription} to {subscriptionPayload.NewSubscriptionInfo.Subscription}.";
                    billingID = await ScheduleSubscriptionBillingAsync(subscriptionPayload.AccountID, subscriptionPayload.NewSubscriptionInfo, description, context);
                }
                else
                {
                    billingID = subscriptionPayload.CurrentSubscriptionInfo.BillingID;
                    await UpdatePaymentSourceInfoAsync(subscriptionPayload.AccountID, billingID, context);
                }

                subscriptionPayload.NewSubscriptionInfo.BillingID = billingID;
                await UpdateSubscriptionInfoAsync(subscriptionPayload.AccountID, subscriptionPayload.CurrentSubscriptionInfo, subscriptionPayload.NewSubscriptionInfo, subscriptionPayload.PromoCode, context);
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::UpgradeFromFreeSubscriptionAsync", ex, context);
                throw;
            }

            return billingID;
        }

        protected static int RemainingDaysFromToday(DateTime? dtDueDate)
        {
            if (FormatValue.IsNull(dtDueDate))
            {
                return 0;
            }

            TimeSpan span = dtDueDate.Value - DateTime.UtcNow;
            return span.Days;
        }

        protected static async Task<decimal> GetProratedAmountAsync(UpdateSubscriptionPayload subscriptionPayload, ILambdaContext context)
        {
            decimal proratedAmount = 0;
            SubscriptionPlan currentPlan = await SubscriptionPlan.GetPlanAsync(subscriptionPayload.AccountID, context);
            if (RecurringFrequency.StringToFrequency(subscriptionPayload.NewSubscriptionInfo.BillingCycle) == RecurringFrequency.Frequency.Monthly)
            {
                // new plan = MONTHLY 

                // monthly -> monthly
                if (RecurringFrequency.StringToFrequency(subscriptionPayload.CurrentSubscriptionInfo.BillingCycle) == RecurringFrequency.Frequency.Monthly)
                {
                    // monthly -> monthly
                    SubscriptionPlan newPlan = SubscriptionPlan.GetPlan(subscriptionPayload.AccountID, subscriptionPayload.NewSubscriptionInfo, context);
                    if (FormatValue.NotNull(newPlan))
                    {
                        // charge for the delta (new suscription price - current subscription price) 
                        decimal priceDifference = await newPlan.GetMonthlyPriceAsync() - await currentPlan.GetMonthlyPriceAsync();
                        int remainingDays = RemainingDaysFromToday(await PaymentOperation.GetSchedulePaymentDueDateAsync(subscriptionPayload.CurrentSubscriptionInfo.BillingID, context));

                        if (remainingDays > 0)
                        {
                            // assume 30 days in a month
                            proratedAmount = (priceDifference / 30) * remainingDays;
                        }
                    }
                }
                else
                {
                    // yearly to monthly -- results in credit for the account
                    throw ResponseStatusFactory.BadRequest($"Cannot upgrade from yearly to monthly!");
                }
            }
            else
            {
                // new plan = ANNUALLY 

                // monthly -> yearly
                if (RecurringFrequency.StringToFrequency(subscriptionPayload.CurrentSubscriptionInfo.BillingCycle) == RecurringFrequency.Frequency.Monthly)
                {
                    SubscriptionPlan newPlan = SubscriptionPlan.GetPlan(subscriptionPayload.AccountID, subscriptionPayload.NewSubscriptionInfo, context);
                    if (FormatValue.NotNull(newPlan))
                    {
                        // charge for the delta (new suscription price - current subscription price) 
                        decimal priceDifference = await newPlan.GetMonthlyPriceAsync() - await currentPlan.GetMonthlyPriceAsync();
                        int remainingDays = RemainingDaysFromToday(await PaymentOperation.GetSchedulePaymentDueDateAsync(subscriptionPayload.CurrentSubscriptionInfo.BillingID, context));

                        if (remainingDays > 0)
                        {
                            // assume 30 days in a month
                            proratedAmount = (priceDifference / 30) * remainingDays;
                        }
                    }
                }
                else
                {
                    // yearly -> yearly
                    SubscriptionPlan newPlan = SubscriptionPlan.GetPlan(subscriptionPayload.AccountID, subscriptionPayload.NewSubscriptionInfo, context);
                    if (FormatValue.NotNull(newPlan))
                    {
                        decimal priceDifference = await newPlan.GetAnnualPriceAsync() - await currentPlan.GetAnnualPriceAsync();
                        int remainingDays = RemainingDaysFromToday(await PaymentOperation.GetSchedulePaymentDueDateAsync(subscriptionPayload.CurrentSubscriptionInfo.BillingID, context));

                        if (remainingDays > 0)
                        {
                            // assume 365 days in a year
                            proratedAmount = (priceDifference / 365) * remainingDays;
                        }
                    }
                }
            }

            return proratedAmount;
        }

        protected static async Task<string> UpgradeFromPaidSubscriptionAsync(UpdateSubscriptionPayload subscriptionPayload, ILambdaContext context)
        {
            string billingID = "";

            try
            {
                // upgrading from paid subscription 
                // check if billing started for the current subsciption,  if started -- adjust billing, if not start new billing 
                SchedulePaymentDb dbSchedulePayment = await DbCRUD<SchedulePaymentDb>.ReadAsync(subscriptionPayload.CurrentSubscriptionInfo.BillingID, context);
                if (FormatValue.NotNull(dbSchedulePayment))
                {
                    SubscriptionPlan newPlan = SubscriptionPlan.GetPlan(subscriptionPayload.AccountID, subscriptionPayload.NewSubscriptionInfo, context);
                    if (FormatValue.NotNull(newPlan))
                    {
                        // update schedule payment transaction with the new plan price amount
                        SchedulePaymentTransactionDb dbPaymentTransaction = await DbCRUD<SchedulePaymentTransactionDb>.ReadAsync(dbSchedulePayment.NextDuePaymentID, context);
                        if (FormatValue.NotNull(dbPaymentTransaction))
                        {
                            await DbCRUD<SchedulePaymentTransactionDb>.UpdateAsync(dbSchedulePayment.NextDuePaymentID, context, put: () => new SchedulePaymentTransactionDb
                            {
                                Amount = newPlan.GetPriceAsync().Result,
                                DueDate = FormatValue.Date(DefaultValue.UtcNow(), "yyyy-MM-dd"),
                                PreviousDueDate = dbPaymentTransaction.DueDate,
                                LastUpdate = DefaultValue.UtcNow()
                            });

                        }

                        // get prorated amount owed
                        decimal proratedDiscountAmount = await GetProratedAmountAsync(subscriptionPayload, context);

                        // update prorated amount to discount when processing the payment - remember to deduct this amount after process 
                        await DbCRUD<SchedulePaymentDb>.UpdateAsync(subscriptionPayload.CurrentSubscriptionInfo.BillingID, context, put: () => new SchedulePaymentDb
                        {
                            Amount = newPlan.GetPriceAsync().Result,
                            ProratedAmount = proratedDiscountAmount,
                            Description = $"Prorated amount owed for switch from {subscriptionPayload.CurrentSubscriptionInfo.Subscription} to {subscriptionPayload.NewSubscriptionInfo.Subscription}",
                            LastUpdate = DefaultValue.UtcNow()
                        });

                        // update payment info
                        await UpdatePaymentSourceInfoAsync(subscriptionPayload.AccountID, subscriptionPayload.CurrentSubscriptionInfo.BillingID, context);

                        // update subscriptioninfo
                        await UpdateSubscriptionInfoAsync(subscriptionPayload.AccountID, subscriptionPayload.CurrentSubscriptionInfo, subscriptionPayload.NewSubscriptionInfo, subscriptionPayload.PromoCode, context);
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::UpgradeFromFreeSubscriptionAsync", ex, context);
                throw;
            }

            return billingID;
        }

        public static async Task ProcessUpdateSubscriptionAsync(UpdateSubscriptionPayload subscriptionPayload, ILambdaContext context)
        {
            try
            {
                // make sure data was not corrupted
                if (await IsUpgradeSubscriptionAsync(subscriptionPayload.AccountID, subscriptionPayload.NewSubscriptionInfo, context))
                {
                    // does current subscription have a billingid
                    if (FormatValue.NotNull(subscriptionPayload.CurrentSubscriptionInfo))
                    {
                        if (FormatValue.EmptyValue(subscriptionPayload.CurrentSubscriptionInfo.BillingID))
                        {
                            await UpgradeFromFreeSubscriptionAsync(subscriptionPayload, context);
                        }
                        else
                        {
                            // upgrading from a paid subscription
                            if (StatusStateType.StringToStatus(subscriptionPayload.CurrentSubscriptionInfo.SubscriptionStatus) == StatusStateType.Type.Canceled)
                            {
                                await UpgradeFromFreeSubscriptionAsync(subscriptionPayload, context);
                            }
                            else
                            {
                                await UpgradeFromPaidSubscriptionAsync(subscriptionPayload, context);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ProcessUpdateSubscriptionAsync", ex, context);
                throw;
            }
        }

        public static async Task<OrganizationSubscription> GetSubscriptionAsync(string accountID, ILambdaContext context)
        {
            OrganizationSubscription orgSubscription = null;

            AccountDb dbAccount = await DbCRUD<AccountDb>.ReadAsync(accountID, context);
            if (FormatValue.NotNull(dbAccount))
            {
                // NA - for those that are grand fathered in. 
                string dueDate = "";
                WalletPaymentSource defaultPaymentSource = null;

                // get next due date
                if (FormatValue.NotNull(dbAccount.SubscriptionInfo))
                {
                    if (StatusStateType.StringToStatus(dbAccount.SubscriptionInfo.SubscriptionStatus) == StatusStateType.Type.Canceled)
                    {
                        dueDate = "";
                    }
                    else
                    {
                        string billingID = dbAccount.SubscriptionInfo.BillingID;
                        if (FormatValue.NotEmptyValue(billingID))
                        {
                            DateTime? dtDueDate = await PaymentOperation.GetSchedulePaymentDueDateAsync(billingID, context);
                            if (FormatValue.NotNull(dtDueDate))
                            {
                                // Convert the DateTime object to the desired format "M/d/yyyy"
                                dueDate = dtDueDate.Value.ToString("MM/dd/yyyy");
                            }
                        }
                    }
                }

                // get default payment source
                GetWalletRequest walletRequest = new GetWalletRequest()
                {
                    AccountID = accountID,
                    WalletContent = new GetWalletContent() { GetBankAccounts = true, GetChargeCards = true }
                };

                MyWallet wallet = await WalletOperation.GetWalletAsync(walletRequest, context);
                if (FormatValue.NotNull(wallet))
                {
                    defaultPaymentSource = wallet.DefaultPaymentSource;
                }

                // available subscriptions
                Dictionary<string, DataModel.Model.Subscription> dictSubscriptions = new Dictionary<string, DataModel.Model.Subscription>()
                {
                    {$"{SubscriptionType.TypeToString(SubscriptionType.Type.Start)}", await SubscriptionOperation.GetSubscriptionAsync($"{AccountType.TypeToString(AccountType.Type.Organization)}-{SubscriptionType.TypeToString(SubscriptionType.Type.Start)}", context) },
                    {$"{SubscriptionType.TypeToString(SubscriptionType.Type.Grow)}", await SubscriptionOperation.GetSubscriptionAsync($"{AccountType.TypeToString(AccountType.Type.Organization)}-{SubscriptionType.TypeToString(SubscriptionType.Type.Grow)}", context) },
                    {$"{SubscriptionType.TypeToString(SubscriptionType.Type.Impact)}", await SubscriptionOperation.GetSubscriptionAsync($"{AccountType.TypeToString(AccountType.Type.Organization)}-{SubscriptionType.TypeToString(SubscriptionType.Type.Impact)}", context) }
                };

                orgSubscription = new OrganizationSubscription()
                {
                    SubscriptionInfo = dbAccount.SubscriptionInfo,
                    Subscriptions = dictSubscriptions,
                    DueDate = dueDate,
                    DefaultPaymentSource = defaultPaymentSource,
                    SubscriptionDetails = await SubscriptionOperation.GetSubscriptionDetailsAsync(accountID, context)
                };
            }

            return orgSubscription;
        }

        public static async Task<SubscriptionSummary> GetSubscriptionSummaryAsync(string accountID, ILambdaContext context)
        {
            SubscriptionSummary summary = null;
            try
            {
                CampaignSummary campaignSummary = new CampaignSummary(accountID, context);
                SummaryDetailInfo campaignSummaryDetails = await campaignSummary.GetSummaryDetailInfoAsync();

                StoreSummary storeSummary = new StoreSummary(accountID, context);
                SummaryDetailInfo storeSummaryDetails = await storeSummary.GetSummaryDetailInfoAsync();

                EventSummary eventSummary = new EventSummary(accountID, context);
                SummaryDetailInfo eventSummaryDetails = await eventSummary.GetSummaryDetailInfoAsync();

                AuctionSummary auctionSummary = new AuctionSummary(accountID, context);
                SummaryDetailInfo auctionSummaryDetails = await auctionSummary.GetSummaryDetailInfoAsync();

                RaffleSummary raffleSummary = new RaffleSummary(accountID, context);
                SummaryDetailInfo raffleSummaryDetails = await raffleSummary.GetSummaryDetailInfoAsync();

                summary = new SubscriptionSummary()
                {
                    AuctionSummary = auctionSummaryDetails,
                    CampaignSummary = campaignSummaryDetails,
                    EventSummary = eventSummaryDetails,
                    RaffleSummary = raffleSummaryDetails,
                    StoreSummary = storeSummaryDetails
                };
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::GetSubscriptionSummaryAsync", ex, context);
                throw;
            }

            return summary;
        }

        public static async Task<CheckoutAddOnItemsResponse> ChargeOnetimeAddOnItemsAsync(
            string accountID,
            List<SubscriptionAddOnItem> onetimeAddOnItems,
            ILambdaContext context)
        {
            CheckoutAddOnItemsResponse checkoutResponse = null;

            try
            {
                if (FormatValue.IsNull(onetimeAddOnItems) || onetimeAddOnItems.Count == 0)
                    return checkoutResponse;

                decimal onetimeAmount = 0;
                List<string> addOnMenuItemIDs = new List<string>();

                foreach (var item in onetimeAddOnItems)
                {
                    if (FormatValue.IsNull(item))
                        continue;

                    if (item.PurchasedUnitQuantity <= 0)
                        continue;

                    onetimeAmount += item.UnitPrice * item.PurchasedUnitQuantity;

                    if (FormatValue.NotEmptyValue(item.AddOnMenuItemID))
                        addOnMenuItemIDs.Add(item.AddOnMenuItemID);
                }

                if (onetimeAmount <= 0)
                    return checkoutResponse;

                ChargeConnectedAccountRequest chargeOnetimeRequest = new ChargeConnectedAccountRequest()
                {
                    AccountID = accountID,
                    Amount = onetimeAmount,
                    Description = $"Subscription addon - onetime charge items.",
                    TransactionType = TransactionType.TypeToString(TransactionType.Type.SubscriptionAddOn),
                    TransactionTypeID = string.Join("|", addOnMenuItemIDs)
                };

                ChargeConnectedAccountResponse chargeResponse =
                    await ProcessorOperation.ChargeAccountAsync(chargeOnetimeRequest, context);

                if (FormatValue.IsNull(chargeResponse))
                    throw ResponseStatusFactory.Failed($"Checkout failed! Failed to charge onetime add-on items!");

                if (!chargeResponse.Paid)
                    throw ResponseStatusFactory.Failed($"Checkout failed! Failed to pay for one time addon items - {chargeResponse.FailureMessage}");

                if (FormatValue.EmptyValue(chargeResponse.PaymentID))
                    throw ResponseStatusFactory.Failed($"Checkout failed! Charge response did not return a payment ID.");

                string paymentID = chargeResponse.PayoutID;

                List<PaidAddOnItem> paidOnetimeAddOnItems = new List<PaidAddOnItem>();

                foreach (var item in onetimeAddOnItems)
                {
                    if (FormatValue.IsNull(item) || item.PurchasedUnitQuantity <= 0)
                        continue;

                    string addOnItemID = item.SubscriptionAddOnItemID;

                    if (FormatValue.NotEmptyValue(item.SubscriptionAddOnItemID))
                    {
                        long purchasedQuantity = item.PurchasedUnitQuantity;

                        SubscriptionAddOnItemDb dbCurrentAddOnItem =
                            await DbCRUD<SubscriptionAddOnItemDb>.ReadAsync(item.SubscriptionAddOnItemID, context);

                        if (FormatValue.NotNull(dbCurrentAddOnItem))
                            purchasedQuantity = dbCurrentAddOnItem.PurchasedUnitQuantity + item.PurchasedUnitQuantity;

                        Logger.LogLine($"ChargeOnetimeAddOnItemsAsync: purchasedQuantity={purchasedQuantity}", context);

                        await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                            accountID,
                            item.SubscriptionAddOnItemID,
                            new SubscriptionAddOnItem()
                            {
                                PurchasedUnitQuantity = purchasedQuantity,
                                PaymentID = paymentID,
                                StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active)
                            },
                            context);
                    }
                    else
                    {
                        SubscriptionAddOnItem subscriptionAddOnItem = new SubscriptionAddOnItem()
                        {
                            PaymentID = paymentID,
                            StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active),
                            AddOnMenuItemID = item.AddOnMenuItemID,
                            Name = item.Name,
                            Frequency = item.Frequency,
                            PurchasedUnitQuantity = item.PurchasedUnitQuantity,
                            UnitPrice = item.UnitPrice,
                            UnitQuantity = item.UnitQuantity,
                            ItemType = item.ItemType,
                            Type = item.Type,
                            OrganizationID = accountID
                        };

                        addOnItemID =
                            await SubscriptionOperation.CreateSubscriptionAddOnItemAsync(
                                accountID,
                                subscriptionAddOnItem,
                                context);
                    }

                    await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(
                        accountID,
                        item.AddOnMenuItemID,
                        item.PurchasedUnitQuantity,
                        context);

                    PaidAddOnItem paidAddOnItem = new PaidAddOnItem()
                    {
                        Price = item.UnitPrice,
                        Quantity = item.PurchasedUnitQuantity,
                        MenuItemID = item.AddOnMenuItemID,
                        ItemName = item.Name,
                        PaymentID = paymentID,
                        Amount = item.UnitPrice * item.PurchasedUnitQuantity,
                        AddOnItemID = addOnItemID
                    };

                    paidOnetimeAddOnItems.Add(paidAddOnItem);
                }

                checkoutResponse = new CheckoutAddOnItemsResponse()
                {
                    OnetimeChargeItems = paidOnetimeAddOnItems
                };
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ChargeOnetimeAddOnItemsAsync", ex, context);
                throw;
            }

            return checkoutResponse;
        }

        public static async Task<List<PaidAddOnItem>> ChargeRecurringAddOnItemsAsync(
            string accountID,
            List<SubscriptionAddOnItem> recurringAddOnItems,
            ILambdaContext context)
        {
            List<PaidAddOnItem> scheduledMonthlyAddOnItems = new List<PaidAddOnItem>();

            try
            {
                if (FormatValue.IsNull(recurringAddOnItems) || recurringAddOnItems.Count == 0)
                    return scheduledMonthlyAddOnItems;

                Logger.LogLine(
                    $"ChargeRecurringAddOnItemsAsync - list = {JsonConvert.SerializeObject(recurringAddOnItems)}",
                    context);

                CheckoutAddOnItemsResponse onetimeChargeResponse =
                    await ChargeOnetimeAddOnItemsAsync(accountID, recurringAddOnItems, context);

                if (FormatValue.IsNull(onetimeChargeResponse) ||
                    FormatValue.IsNull(onetimeChargeResponse.OnetimeChargeItems) ||
                    onetimeChargeResponse.OnetimeChargeItems.Count == 0)
                {
                    return scheduledMonthlyAddOnItems;
                }

                List<PaidAddOnItem> paidItems = onetimeChargeResponse.OnetimeChargeItems;

                Logger.LogLine(
                    $"ChargeRecurringAddOnItemsAsync - paidItems = {JsonConvert.SerializeObject(paidItems)}",
                    context);

                foreach (var paidItem in paidItems)
                {
                    Logger.LogLine(
                        $"ChargeRecurringAddOnItemsAsync - paidItem = {paidItem.AddOnItemID}.",
                        context);

                    SubscriptionAddOnItem addOnItem =
                        recurringAddOnItems.FirstOrDefault(item =>
                            FormatValue.IsEqual(item.AddOnMenuItemID, paidItem.MenuItemID));

                    if (FormatValue.IsNull(addOnItem))
                    {
                        Logger.LogLine(
                            $"WARN: Unable to match recurring addon item for menu item - {paidItem.MenuItemID}",
                            context);

                        continue;
                    }

                    if (FormatValue.EmptyValue(paidItem.AddOnItemID))
                    {
                        throw ResponseStatusFactory.Failed(
                            $"Paid add-on item did not return AddOnItemID for menu item - {paidItem.MenuItemID}");
                    }

                    addOnItem.SubscriptionAddOnItemID = paidItem.AddOnItemID;

                    Logger.LogLine(
                        $"ChargeRecurringAddOnItemsAsync - item = {addOnItem.Name} | AddOnItemID = {addOnItem.SubscriptionAddOnItemID} | Amount = {addOnItem.UnitPrice * addOnItem.PurchasedUnitQuantity}",
                        context);

                    string schedulePaymentID =
                        await ScheduleRecurringPaymentForAddOnItemAsync(accountID, addOnItem, context);

                    if (FormatValue.EmptyValue(schedulePaymentID))
                    {
                        Logger.LogLine(
                            $"ERROR: Unable to schedule recurring payment for addon subscription. SubscriptionAddonID is {addOnItem.SubscriptionAddOnItemID}!",
                            context);

                        continue;
                    }

                    paidItem.PaymentID = schedulePaymentID;
                    paidItem.Status = StatusStateType.StatusToString(StatusStateType.Type.Success);

                    scheduledMonthlyAddOnItems.Add(paidItem);
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ChargeRecurringAddOnItemsAsync", ex, context);
                throw;
            }

            return scheduledMonthlyAddOnItems;
        }

        public static async Task<string> ScheduleRecurringPaymentForAddOnItemAsync(
            string accountID,
            SubscriptionAddOnItem recurringAddOnItem,
            ILambdaContext context)
        {
            string scheduledPaymentID = "";

            try
            {
                if (FormatValue.IsNull(recurringAddOnItem))
                    return scheduledPaymentID;

                if (FormatValue.EmptyValue(recurringAddOnItem.SubscriptionAddOnItemID))
                {
                    throw ResponseStatusFactory.BadRequest(
                        $"SubscriptionAddOnItemID is required before scheduling recurring add-on payment.");
                }

                long purchasedQuantity =
                    recurringAddOnItem.TargetPurchasedUnitQuantity > 0
                        ? recurringAddOnItem.TargetPurchasedUnitQuantity
                        : recurringAddOnItem.PurchasedUnitQuantity;

                if (purchasedQuantity <= 0)
                {
                    throw ResponseStatusFactory.BadRequest(
                        $"Purchased quantity must be greater than zero for recurring add-on item - {recurringAddOnItem.Name}.");
                }

                WalletPaymentSource defaultPaymentSource =
                    await WalletOperation.GetDefaultPaymentSourceAsync(accountID, context);

                SchedulePayment schedulePayment = new SchedulePayment()
                {
                    Amount = recurringAddOnItem.UnitPrice * purchasedQuantity,
                    Frequency = recurringAddOnItem.Frequency,
                    AppName = GetAliasApp(context),
                    Description = $"Schedule payment for AddOn - {recurringAddOnItem.Name}",
                    PayerAccountID = accountID,
                    PayeeAccountID = AppConfigSettings.MASTER_ACCOUNT_ID,
                    Runway = GetAlias(context),
                    ScheduleType = SchedulePaymentType.TypeToString(SchedulePaymentType.Type.SubscriptionAddOn),
                    StartDate = DefaultValue.UtcNow(),
                    TargetSourceName = recurringAddOnItem.Name,
                    TargetSourceType = TransactionType.TypeToString(TransactionType.Type.SubscriptionAddOn),
                    TargetSourceID = recurringAddOnItem.SubscriptionAddOnItemID,
                    PaymentSourceID = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceID : "",
                    PaymentSourceType = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceType : "",
                    PaymentSourceName = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceName : ""
                };

                CreateSchedulePaymentRequest createSchedulePaymentRequest =
                    new CreateSchedulePaymentRequest()
                    {
                        AccountID = accountID,
                        SchedulePayment = schedulePayment
                    };

                Logger.LogLine(
                    $"ScheduleRecurringPaymentForAddOnItemAsync - CreateSchedulePaymentRequest = {JsonConvert.SerializeObject(createSchedulePaymentRequest)}",
                    context);

                InvokeResponse response =
                    await InvokeAsync(
                        "scanpay_create_schedule_payment",
                        JsonConvert.SerializeObject(createSchedulePaymentRequest),
                        context);

                string createSchedulePaymentResponseJson =
                    MemoryStreamToString(response.Payload);

                if (FormatValue.EmptyValue(createSchedulePaymentResponseJson))
                {
                    throw ResponseStatusFactory.Failed(
                        $"Failed to schedule recurring payment for add-on item - {recurringAddOnItem.Name}. Empty response.");
                }

                CreateSchedulePaymentResponse createSchedulePaymentResponse =
                    JsonConvert.DeserializeObject<CreateSchedulePaymentResponse>(
                        createSchedulePaymentResponseJson);

                if (FormatValue.IsNull(createSchedulePaymentResponse))
                {
                    throw ResponseStatusFactory.Failed(
                        $"Failed to schedule recurring payment for add-on item - {recurringAddOnItem.Name}. Invalid response.");
                }

                scheduledPaymentID = createSchedulePaymentResponse.SchedulePaymentID;

                if (FormatValue.EmptyValue(scheduledPaymentID))
                {
                    throw ResponseStatusFactory.Failed(
                        $"Failed to schedule recurring payment for add-on item - {recurringAddOnItem.Name}. SchedulePaymentID missing.");
                }

                await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                    accountID,
                    recurringAddOnItem.SubscriptionAddOnItemID,
                    new SubscriptionAddOnItem()
                    {
                        PaymentID = scheduledPaymentID,
                        StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active),
                        PurchasedUnitQuantity = purchasedQuantity
                    },
                    context);

                Logger.LogLine(
                    $"ScheduleRecurringPaymentForAddOnItemAsync - ScheduledPaymentID = {scheduledPaymentID} for AddOnItemID = {recurringAddOnItem.SubscriptionAddOnItemID} | PurchasedQuantity = {purchasedQuantity}",
                    context);
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ScheduleRecurringPaymentForAddOnItemAsync", ex, context);
                throw;
            }

            return scheduledPaymentID;
        }

        public static async Task<List<PaidAddOnItem>> ScheduleRecurringPaymentForAddOnItemsAsync(string accountID, List<SubscriptionAddOnItem> recurringAddOnItems, ILambdaContext context)
        {
            List<PaidAddOnItem> scheduledMonthlyAddOnItems = new List<PaidAddOnItem>();
            try
            {
                if (FormatValue.NotNull(recurringAddOnItems) && recurringAddOnItems.Count > 0)
                {
                    // default payment source
                    WalletPaymentSource defaultPaymentSource = await WalletOperation.GetDefaultPaymentSourceAsync(accountID, context);

                    string paymentID = "";

                    foreach (var item in recurringAddOnItems)
                    {
                        // schedule billing for the add-on item
                        // payer = org and payee = GiveAnywhere
                        SchedulePayment schedulePayment = new SchedulePayment()
                        {
                            Amount = item.UnitPrice * item.PurchasedUnitQuantity,
                            Frequency = item.Frequency,
                            AppName = GetAliasApp(context),
                            Description = $"Schedule payment for AddOn - {item.Name}",
                            PayerAccountID = accountID,
                            PayeeAccountID = AppConfigSettings.MASTER_ACCOUNT_ID,
                            Runway = GetAlias(context),
                            ScheduleType = SchedulePaymentType.TypeToString(SchedulePaymentType.Type.SubscriptionAddOn),
                            StartDate = DefaultValue.UtcNow(),
                            TargetSourceName = item.Name,
                            TargetSourceType = TransactionType.TypeToString(TransactionType.Type.SubscriptionAddOn),
                            TargetSourceID = item.SubscriptionAddOnItemID,
                            PaymentSourceID = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceID : "",
                            PaymentSourceType = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceType : "",
                            PaymentSourceName = FormatValue.NotNull(defaultPaymentSource) ? defaultPaymentSource.PaymentSourceName : ""
                        };

                        CreateSchedulePaymentRequest createSchedulePaymentRequest = new CreateSchedulePaymentRequest()
                        {
                            AccountID = accountID,
                            SchedulePayment = schedulePayment
                        };

                        InvokeResponse response = await InvokeAsync("scanpay_create_schedule_payment", JsonConvert.SerializeObject(createSchedulePaymentRequest), context);
                        string createSchedulePaymentResponseJson = MemoryStreamToString(response.Payload);
                        if (FormatValue.NotEmptyValue(createSchedulePaymentResponseJson))
                        {
                            CreateSchedulePaymentResponse createSchedulePaymentResponse = JsonConvert.DeserializeObject<CreateSchedulePaymentResponse>(createSchedulePaymentResponseJson);
                            if (FormatValue.NotNull(createSchedulePaymentResponse))
                            {
                                string addonItemID = "";
                                paymentID = createSchedulePaymentResponse.SchedulePaymentID;

                                if (FormatValue.NotEmptyValue(paymentID))
                                {
                                    if (FormatValue.NotEmptyValue(item.SubscriptionAddOnItemID))
                                    {
                                        long purchasedQuantity = item.PurchasedUnitQuantity;
                                        SubscriptionAddOnItemDb dbCurrentAddOnItem = await DbCRUD<SubscriptionAddOnItemDb>.ReadAsync(item.SubscriptionAddOnItemID, context);
                                        if (FormatValue.NotNull(dbCurrentAddOnItem))
                                        {
                                            purchasedQuantity = dbCurrentAddOnItem.PurchasedUnitQuantity + item.PurchasedUnitQuantity;
                                        }

                                        // update existing item
                                        await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(accountID, item.SubscriptionAddOnItemID,
                                            new SubscriptionAddOnItem() { PurchasedUnitQuantity = purchasedQuantity, PaymentID = paymentID, StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active) }, context);
                                    }
                                    else
                                    {
                                        // add new item
                                        SubscriptionAddOnItem subscriptionAddOnItem = new SubscriptionAddOnItem()
                                        {
                                            PaymentID = paymentID,
                                            StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active),
                                            AddOnMenuItemID = item.AddOnMenuItemID,
                                            Name = item.Name,
                                            Frequency = item.Frequency,
                                            PurchasedUnitQuantity = item.PurchasedUnitQuantity,
                                            UnitPrice = item.UnitPrice,
                                            UnitQuantity = item.UnitQuantity,
                                            ItemType = item.ItemType,
                                            Type = item.Type,
                                            OrganizationID = accountID
                                        };

                                        addonItemID = await SubscriptionOperation.CreateSubscriptionAddOnItemAsync(accountID, subscriptionAddOnItem, context);
                                    }

                                    // Adjust allowance with AddOn purchase
                                    await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(accountID, item.AddOnMenuItemID, item.PurchasedUnitQuantity, context);

                                    PaidAddOnItem paidAddOnItem = new PaidAddOnItem()
                                    {
                                        Price = item.UnitPrice,
                                        Quantity = item.UnitQuantity,
                                        MenuItemID = item.AddOnMenuItemID,
                                        ItemName = item.Name,
                                        PaymentID = paymentID,
                                        Amount = (item.UnitPrice * item.PurchasedUnitQuantity),
                                        AddOnItemID = FormatValue.NotEmptyValue(item.SubscriptionAddOnItemID) ? item.SubscriptionAddOnItemID : addonItemID
                                    };

                                    scheduledMonthlyAddOnItems.Add(paidAddOnItem);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ScheduleRecurringPaymentForAddOnItemsAsync", ex, context);
                throw;
            }
            return scheduledMonthlyAddOnItems;
        }

        public static async Task<CheckoutAddOnItemsResponse> AddOrUpdateAddOnItemsAsync(string accountID, List<SubscriptionAddOnItem> items, ILambdaContext context)
        {
            CheckoutAddOnItemsResponse addOnItemsResponse = null;
            try
            {
                // sort onetime addons
                var onetimeAddOnItems = items.Where(item => FormatValue.IsEqual(item.Frequency, RecurringFrequency.FrequencyToString(RecurringFrequency.Frequency.Onetime))).ToList();
                addOnItemsResponse = await ChargeOnetimeAddOnItemsAsync(accountID, onetimeAddOnItems, context);

                if (FormatValue.IsNull(addOnItemsResponse))
                {
                    addOnItemsResponse = new CheckoutAddOnItemsResponse();
                }

                // schedule the recurring addon item to the next billing date
                // sort recurring addons - each will have their own billing schedule as each can be cancelled independently
                var monthlyAddOnItems = items.Where(item => FormatValue.IsEqual(item.Frequency, RecurringFrequency.FrequencyToString(RecurringFrequency.Frequency.Monthly))).ToList();
                addOnItemsResponse.ScheduleChargeItems = await ChargeRecurringAddOnItemsAsync(accountID, monthlyAddOnItems, context);
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ScheduleRecurringPaymentForAddOnItemsAsync", ex, context);
                throw;
            }
            return addOnItemsResponse;
        }


        public static async Task<CheckoutAddOnItemsResponse> CheckoutAddOnItemsAsync(string accountID, ILambdaContext context)
        {
            CheckoutAddOnItemsResponse checoutResponse = null;
            try
            {
                // loop through each addon in cart, base on recurring frquency - onetime/recurring.  
                List<SubscriptionAddOnItem> addOnItems = await SubscriptionOperation.GetSubscriptionAddOnItemsInCartAsync(accountID, context);
                if (FormatValue.IsNull(addOnItems) || addOnItems.Count == 0)
                {
                    throw ResponseStatusFactory.BadRequest($"No add-on items in cart for checkout!");
                }

                checoutResponse = await AddOrUpdateAddOnItemsAsync(accountID, addOnItems, context);
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::CheckoutAddOnItemsAsync", ex, context);
                throw;
            }
            return checoutResponse;
        }

        public static async Task<CancelAddOnItemResponse> CancelOnetimeAddOnItemAsync(
            string accountID,
            string addOnItemID,
            ILambdaContext context)
        {
            CancelAddOnItemResponse cancelResponse = null;

            try
            {
                SubscriptionAddOnItem item =
                    await SubscriptionOperation.GetSubscriptionAddOnItemAsync(
                        accountID,
                        addOnItemID,
                        context);

                if (FormatValue.IsNull(item))
                    throw ResponseStatusFactory.BadRequest(
                        $"Cannot find add-on item - {addOnItemID} for account - {accountID}");

                if (FormatValue.EmptyValue(item.PaymentID))
                    throw ResponseStatusFactory.BadRequest(
                        $"Cannot find payment for add-on item - {item.Name}");

                PaymentTransactionDb dbPayment =
                    await DbCRUD<PaymentTransactionDb>.ReadAsync(
                        item.PaymentID,
                        context);

                if (FormatValue.IsNull(dbPayment))
                    throw ResponseStatusFactory.BadRequest(
                        $"Cannot find payment transaction - {item.PaymentID}");

                string currentStatus = dbPayment.StatusState ?? "";

                bool isProcessingOrPending =
                    TransactionStatus.StringToStatus(currentStatus) == TransactionStatus.Status.Processing ||
                    StatusStateType.StringToStatus(currentStatus) == StatusStateType.Type.Pending;

                bool isSucceededOrCharged =
                    TransactionStatus.StringToStatus(currentStatus) == TransactionStatus.Status.Success ||
                    TransactionStatus.StringToStatus(currentStatus) == TransactionStatus.Status.Charged ||
                    StatusStateType.StringToStatus(currentStatus) == StatusStateType.Type.Success;

                if (isProcessingOrPending)
                {
                    CancelPaymentRequest cancelRequest = new CancelPaymentRequest
                    {
                        TransactionID = dbPayment.TransactionID,
                        PaymentIntentID = dbPayment.PaymentIntentID,
                        CancellationReason = "requested_by_customer"
                    };

                    CancelAchPaymentResponse cancelPaymentResponse =
                        await ProcessorOperation.CancelPaymentAsync(
                            cancelRequest,
                            context);

                    if (FormatValue.IsNull(cancelPaymentResponse))
                        throw ResponseStatusFactory.Failed(
                            $"Failed to cancel pending payment for add-on item - {item.Name}");

                    if (!cancelPaymentResponse.Canceled &&
                        !cancelPaymentResponse.CancelRequested)
                    {
                        throw ResponseStatusFactory.Failed(
                            $"Payment could not be canceled for add-on item - {item.Name}. {cancelPaymentResponse.Message}");
                    }

                    if (cancelPaymentResponse.Canceled)
                    {
                        await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                            accountID,
                            item.SubscriptionAddOnItemID,
                            new SubscriptionAddOnItem
                            {
                                StatusState = StatusStateType.StatusToString(StatusStateType.Type.Canceled),
                                EndOn = DefaultValue.UtcNow()
                            },
                            context);

                        await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(
                            accountID,
                            item.AddOnMenuItemID,
                            item.PurchasedUnitQuantity * -1,
                            context);
                    }

                    cancelResponse = new CancelAddOnItemResponse
                    {
                        Message = cancelPaymentResponse.Message,
                        Status = cancelPaymentResponse.Canceled
                            ? StatusStateType.StatusToString(StatusStateType.Type.Success)
                            : StatusStateType.StatusToString(StatusStateType.Type.Processing),
                        PaymentID = dbPayment.TransactionID
                    };

                    return cancelResponse;
                }

                if (isSucceededOrCharged)
                {
                    RefundPaymentRequest refundRequest = new RefundPaymentRequest
                    {
                        TransactionID = dbPayment.TransactionID,
                        PaymentIntentID = dbPayment.PaymentIntentID,
                        Amount = dbPayment.PaymentAmount,
                        Reason = "requested_by_customer"
                    };

                    RefundPaymentResponse refundResponse =
                        await ProcessorOperation.RefundPaymentAsync(
                            refundRequest,
                            context);

                    if (FormatValue.IsNull(refundResponse) || !refundResponse.Success)
                    {
                        throw ResponseStatusFactory.Failed(
                            $"Failed to refund payment for canceled add-on item - {item.Name}. Error - {refundResponse?.Message}");
                    }

                    await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                        accountID,
                        item.SubscriptionAddOnItemID,
                        new SubscriptionAddOnItem
                        {
                            StatusState = StatusStateType.StatusToString(StatusStateType.Type.Canceled),
                            EndOn = DefaultValue.UtcNow()
                        },
                        context);

                    await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(
                        accountID,
                        item.AddOnMenuItemID,
                        item.PurchasedUnitQuantity * -1,
                        context);

                    cancelResponse = new CancelAddOnItemResponse
                    {
                        Message =
                            $"Successfully canceled onetime add-on item - {item.Name}. Refund submitted for {dbPayment.PaymentAmount}.",
                        Status = StatusStateType.StatusToString(StatusStateType.Type.Success),
                        PaymentID = refundResponse.RefundID
                    };

                    return cancelResponse;
                }

                throw ResponseStatusFactory.BadRequest(
                    $"Cannot cancel add-on item - {item.Name}. Payment status is {currentStatus}.");
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error(
                    "SubscriptionManager::CancelOnetimeAddOnItemAsync",
                    ex,
                    context);

                throw;
            }
        }


        public static async Task<CancelAddOnItemResponse> CancelRecurringAddOnItemAsync(
            string accountID,
            string addOnItemID,
            ILambdaContext context)
        {
            CancelAddOnItemResponse cancelResponse = null;

            try
            {
                SubscriptionAddOnItem item =
                    await SubscriptionOperation.GetSubscriptionAddOnItemAsync(
                        accountID,
                        addOnItemID,
                        context);

                if (FormatValue.IsNull(item))
                    throw ResponseStatusFactory.BadRequest(
                        $"Cannot find add-on item - {addOnItemID} for account - {accountID}");

                if (FormatValue.EmptyValue(item.PaymentID))
                    throw ResponseStatusFactory.BadRequest(
                        $"Cannot find schedule payment for add-on item - {item.Name}");

                SchedulePaymentDb dbSchedulePayment =
                    await DbCRUD<SchedulePaymentDb>.ReadAsync(item.PaymentID, context);

                if (FormatValue.IsNull(dbSchedulePayment))
                    throw ResponseStatusFactory.BadRequest(
                        $"Cannot find schedule payment - {item.PaymentID} for add-on item - {item.Name}");

                if (FormatValue.NotEmptyValue(dbSchedulePayment.NextDuePaymentID))
                {
                    SchedulePaymentTransactionDb dbScheduleTransaction =
                        await DbCRUD<SchedulePaymentTransactionDb>.ReadAsync(
                            dbSchedulePayment.NextDuePaymentID,
                            context);

                    if (FormatValue.NotNull(dbScheduleTransaction))
                    {
                        bool scheduleTransactionProcessing =
                            TransactionStatus.StringToStatus(dbScheduleTransaction.StatusState) ==
                                TransactionStatus.Status.Processing ||
                            StatusStateType.StringToStatus(dbScheduleTransaction.StatusState) ==
                                StatusStateType.Type.Pending;

                        if (scheduleTransactionProcessing &&
                            FormatValue.NotEmptyValue(dbScheduleTransaction.TransactionID))
                        {
                            PaymentTransactionDb dbPayment =
                                await DbCRUD<PaymentTransactionDb>.ReadAsync(
                                    dbScheduleTransaction.TransactionID,
                                    context);

                            if (FormatValue.NotNull(dbPayment))
                            {
                                CancelPaymentRequest cancelRequest =
                                    new CancelPaymentRequest
                                    {
                                        TransactionID = dbPayment.TransactionID,
                                        PaymentIntentID = dbPayment.PaymentIntentID,
                                        CancellationReason = "requested_by_customer"
                                    };

                                CancelAchPaymentResponse cancelPaymentResponse =
                                    await ProcessorOperation.CancelPaymentAsync(
                                        cancelRequest,
                                        context);

                                if (FormatValue.IsNull(cancelPaymentResponse))
                                    throw ResponseStatusFactory.Failed(
                                        $"Failed to cancel processing payment for monthly add-on item - {item.Name}");

                                if (!cancelPaymentResponse.Canceled &&
                                    !cancelPaymentResponse.CancelRequested)
                                {
                                    throw ResponseStatusFactory.Failed(
                                        $"Payment could not be canceled for monthly add-on item - {item.Name}. {cancelPaymentResponse.Message}");
                                }
                            }
                        }

                        await DbCRUD<SchedulePaymentTransactionDb>.UpdateAsync(
                            dbScheduleTransaction.SchedulePaymentTransactionID,
                            context,
                            put: () => new SchedulePaymentTransactionDb
                            {
                                StatusState = TransactionStatus.StatusToString(TransactionStatus.Status.Canceled),
                                StatusReason = $"Recurring add-on item canceled - {item.Name}.",
                                LastUpdate = DefaultValue.UtcNow()
                            });
                    }
                }

                await PaymentOperation.CancelSchedulePaymentAsync(
                    item.PaymentID,
                    SchedulePaymentType.TypeToString(SchedulePaymentType.Type.SubscriptionAddOn),
                    context);

                await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                    accountID,
                    item.SubscriptionAddOnItemID,
                    new SubscriptionAddOnItem
                    {
                        StatusState = StatusStateType.StatusToString(StatusStateType.Type.Canceled),
                        EndOn = DefaultValue.UtcNow()
                    },
                    context);

                await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(
                    accountID,
                    item.AddOnMenuItemID,
                    item.PurchasedUnitQuantity * -1,
                    context);

                cancelResponse = new CancelAddOnItemResponse
                {
                    Message = $"Successfully canceled monthly add-on item - {item.Name}.",
                    Status = StatusStateType.StatusToString(StatusStateType.Type.Success),
                    PaymentID = item.PaymentID
                };
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error(
                    "SubscriptionManager::CancelRecurringAddOnItemAsync",
                    ex,
                    context);

                throw;
            }

            return cancelResponse;
        }

        public static async Task<CancelAddOnItemResponse> CancelAddOnItemAsync(string accountID, string addOnItemID, ILambdaContext context)
        {
            CancelAddOnItemResponse cancelResponse = null;
            try
            {
                SubscriptionAddOnItem item = await SubscriptionOperation.GetSubscriptionAddOnItemAsync(accountID, addOnItemID, context);
                if (FormatValue.NotNull(item))
                {
                    if (RecurringFrequency.StringToFrequency(item.Frequency) == RecurringFrequency.Frequency.Onetime)
                    {
                        cancelResponse = await CancelOnetimeAddOnItemAsync(accountID, addOnItemID, context);
                    }
                    else if (RecurringFrequency.StringToFrequency(item.Frequency) == RecurringFrequency.Frequency.Monthly)
                    {
                        cancelResponse = await CancelRecurringAddOnItemAsync(accountID, addOnItemID, context);
                    }
                    else
                    {
                        throw ResponseStatusFactory.Failed($"Unsupported recurring frequency - {item.Frequency} for add-on item - {item.Name}");
                    }
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::CancelAddOnItemAsync", ex, context);
                throw;
            }

            return cancelResponse;
        }

        public static async Task<CancelAddOnItemResponse> HandlePartialCancelAsync(
            string accountID,
            SubscriptionAddOnItem item,
            ILambdaContext context)
        {
            CancelAddOnItemResponse cancelResponse = null;

            try
            {
                if (FormatValue.IsNull(item))
                    return cancelResponse;

                if (FormatValue.EmptyValue(item.SubscriptionAddOnItemID))
                    throw ResponseStatusFactory.BadRequest($"SubscriptionAddOnItemID is required for partial cancel.");

                SubscriptionAddOnItemDb dbCurrentAddOnItem =
                    await DbCRUD<SubscriptionAddOnItemDb>.ReadAsync(item.SubscriptionAddOnItemID, context);

                if (FormatValue.IsNull(dbCurrentAddOnItem))
                    throw ResponseStatusFactory.BadRequest($"Cannot find add-on item - {item.SubscriptionAddOnItemID}");

                long cancelQuantity = item.PurchasedUnitQuantity;
                long currentQuantity = dbCurrentAddOnItem.PurchasedUnitQuantity;

                long remainingQuantity =
                    item.TargetPurchasedUnitQuantity >= 0
                        ? item.TargetPurchasedUnitQuantity
                        : currentQuantity - cancelQuantity;

                if (cancelQuantity <= 0)
                    throw ResponseStatusFactory.BadRequest($"Cancel quantity must be greater than zero.");

                if (cancelQuantity > currentQuantity)
                    throw ResponseStatusFactory.BadRequest($"Cancel quantity cannot exceed current purchased quantity.");

                if (remainingQuantity < 0)
                    throw ResponseStatusFactory.BadRequest($"Remaining quantity cannot be less than zero.");

                decimal unitPrice = item.UnitPrice > 0
                    ? item.UnitPrice
                    : dbCurrentAddOnItem.UnitPrice;

                decimal refundAmount = unitPrice * cancelQuantity;

                if (refundAmount <= 0)
                    return cancelResponse;

                string frequency = FormatValue.NotEmptyValue(item.Frequency)
                    ? item.Frequency
                    : dbCurrentAddOnItem.Frequency;

                string itemName = FormatValue.NotEmptyValue(item.Name)
                    ? item.Name
                    : dbCurrentAddOnItem.Name;

                string addOnMenuItemID = FormatValue.NotEmptyValue(item.AddOnMenuItemID)
                    ? item.AddOnMenuItemID
                    : dbCurrentAddOnItem.AddOnMenuItemID;

                if (RecurringFrequency.StringToFrequency(frequency) == RecurringFrequency.Frequency.Onetime)
                {
                    string paymentID = FormatValue.NotEmptyValue(item.PaymentID)
                        ? item.PaymentID
                        : dbCurrentAddOnItem.PaymentID;

                    if (FormatValue.EmptyValue(paymentID))
                        throw ResponseStatusFactory.BadRequest($"Cannot find payment for add-on item - {itemName}");

                    PaymentTransactionDb dbPayment =
                        await DbCRUD<PaymentTransactionDb>.ReadAsync(paymentID, context);

                    if (FormatValue.IsNull(dbPayment))
                        throw ResponseStatusFactory.BadRequest($"Cannot find payment transaction - {paymentID}");

                    string refundPaymentID = FormatValue.NewID();

                    PayoutAccountRequest refundRequest = new PayoutAccountRequest()
                    {
                        AccountID = accountID,
                        Amount = refundAmount,
                        Description = $"Reduced addon quantity by {cancelQuantity} at unit price of {unitPrice}. Payment to connected account - {accountID}.",
                        TransactionTypeID = refundPaymentID,
                        ReferenceID = paymentID,
                        TransactionType = TransactionType.TypeToString(TransactionType.Type.Refund)
                    };

                    PayoutAccountResponse payoutResponse =
                        await ProcessorOperation.PayAccountAsync(refundRequest, context);

                    if (FormatValue.IsNull(payoutResponse) || !payoutResponse.Paid)
                    {
                        throw ResponseStatusFactory.Failed(
                            $"Failed to refund payment for canceled add-on item - {itemName}. Error - {payoutResponse?.FailureMessage}");
                    }

                    await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                        accountID,
                        item.SubscriptionAddOnItemID,
                        new SubscriptionAddOnItem()
                        {
                            PurchasedUnitQuantity = remainingQuantity,
                            StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active)
                        },
                        context);

                    await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(
                        accountID,
                        addOnMenuItemID,
                        cancelQuantity * -1,
                        context);

                    cancelResponse = new CancelAddOnItemResponse()
                    {
                        Message = $"Successfully reduced onetime add-on item - {itemName}. Refund payment - {refundAmount} to connected account - {accountID}",
                        Status = StatusStateType.StatusToString(StatusStateType.Type.Success),
                        PaymentID = refundPaymentID
                    };
                }
                else if (RecurringFrequency.StringToFrequency(frequency) == RecurringFrequency.Frequency.Monthly)
                {
                    string schedulePaymentID = FormatValue.NotEmptyValue(item.PaymentID)
                        ? item.PaymentID
                        : dbCurrentAddOnItem.PaymentID;

                    if (FormatValue.EmptyValue(schedulePaymentID))
                        throw ResponseStatusFactory.BadRequest($"Cannot find schedule payment for add-on item - {itemName}");

                    SchedulePayment schedulePayment =
                        await PaymentOperation.GetSchedulePaymentAsync(accountID, schedulePaymentID, context);

                    if (FormatValue.IsNull(schedulePayment))
                        throw ResponseStatusFactory.BadRequest($"Cannot find schedule payment - {schedulePaymentID} for add-on item - {itemName}");

                    schedulePayment.Amount = Math.Max(0, schedulePayment.Amount - refundAmount);

                    await PaymentOperation.UpdateSchedulePaymentAsync(
                        SchedulePaymentType.TypeToString(SchedulePaymentType.Type.SubscriptionAddOn),
                        accountID,
                        "",
                        schedulePaymentID,
                        schedulePayment,
                        context);

                    await SubscriptionOperation.UpdateSubscriptionAddOnItemAsyncAsync(
                        accountID,
                        item.SubscriptionAddOnItemID,
                        new SubscriptionAddOnItem()
                        {
                            PurchasedUnitQuantity = remainingQuantity,
                            StatusState = StatusStateType.StatusToString(StatusStateType.Type.Active)
                        },
                        context);

                    await SubscriptionOperation.AdjustSubscriptionAddOnsAsync(
                        accountID,
                        addOnMenuItemID,
                        cancelQuantity * -1,
                        context);

                    cancelResponse = new CancelAddOnItemResponse()
                    {
                        Message = $"Successfully reduced monthly add-on item - {itemName}.",
                        Status = StatusStateType.StatusToString(StatusStateType.Type.Success)
                    };
                }
                else
                {
                    throw ResponseStatusFactory.Failed(
                        $"Unsupported recurring frequency - {frequency} for add-on item - {itemName}");
                }
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::HandlePartialCancelAsync", ex, context);
                throw;
            }

            return cancelResponse;
        }

        public static async Task<ProcessAddOnItemsResponse> ProcessAddOnItemsAsync(
            string accountID,
            List<SubscriptionAddOnItem> items,
            ILambdaContext context,
            bool process = true)
        {
            ProcessAddOnItemsResponse processResponse = null;

            try
            {
                if (FormatValue.IsNull(items) || items.Count == 0)
                    return processResponse;

                List<SubscriptionAddOnItem> addItems = new List<SubscriptionAddOnItem>();
                List<SubscriptionAddOnItem> cancelItems = new List<SubscriptionAddOnItem>();

                List<SubscriptionAddOnItem> currentItems =
                    await SubscriptionOperation.GetSubscriptionAddOnItemsAsync(accountID, context)
                    ?? new List<SubscriptionAddOnItem>();

                foreach (var requestedItem in items)
                {
                    if (FormatValue.IsNull(requestedItem))
                        continue;

                    long quantityChange = requestedItem.QuantityChange;

                    if (quantityChange == 0)
                        continue;

                    var currentItem =
                        currentItems.FirstOrDefault(i =>
                            FormatValue.NotEmptyValue(requestedItem.SubscriptionAddOnItemID) &&
                            FormatValue.IsEqual(i.SubscriptionAddOnItemID, requestedItem.SubscriptionAddOnItemID))
                        ??
                        currentItems.FirstOrDefault(i =>
                            FormatValue.IsEqual(i.AddOnMenuItemID, requestedItem.AddOnMenuItemID));

                    if (quantityChange > 0)
                    {
                        var addDelta = CloneAddOnItem(requestedItem, quantityChange);

                        if (FormatValue.NotNull(currentItem))
                        {
                            addDelta.SubscriptionAddOnItemID = currentItem.SubscriptionAddOnItemID;
                            addDelta.PaymentID = currentItem.PaymentID;
                        }

                        addDelta.TargetPurchasedUnitQuantity =
                            FormatValue.NotNull(currentItem)
                                ? currentItem.PurchasedUnitQuantity + quantityChange
                                : quantityChange;

                        addDelta.Frequency = FormatValue.NotEmptyValue(requestedItem.Frequency)
                             ? requestedItem.Frequency
                             : addDelta.Frequency;
                        
                        addItems.Add(addDelta);
                    }
                    else
                    {
                        long cancelQty = Math.Abs(quantityChange);

                        if (FormatValue.IsNull(currentItem))
                        {
                            throw ResponseStatusFactory.BadRequest(
                                $"Cannot cancel add-on item {requestedItem.Name}. Existing add-on item was not found.");
                        }

                        long finalQty = currentItem.PurchasedUnitQuantity - cancelQty;

                        if (finalQty < 0)
                        {
                            throw ResponseStatusFactory.BadRequest(
                                $"Cannot cancel {cancelQty} unit(s) for add-on {currentItem.Name}. Current purchased quantity is {currentItem.PurchasedUnitQuantity}.");
                        }

                        var cancelDelta = CloneAddOnItem(currentItem, cancelQty);

                        cancelDelta.SubscriptionAddOnItemID = currentItem.SubscriptionAddOnItemID;
                        cancelDelta.PaymentID = currentItem.PaymentID;
                        cancelDelta.TargetPurchasedUnitQuantity = finalQty;

                        // preserve request intent
                        cancelDelta.Frequency = FormatValue.NotEmptyValue(requestedItem.Frequency)
                            ? requestedItem.Frequency
                            : currentItem.Frequency;

                        cancelDelta.Action = requestedItem.Action;

                        cancelItems.Add(cancelDelta);
                    }
                }

                if (addItems.Count > 0 && process)
                {
                    await AddOrUpdateAddOnItemsAsync(accountID, addItems, context);
                }

                if (cancelItems.Count > 0 && process)
                {
                    foreach (var cancelItem in cancelItems)
                    {
                        if (cancelItem.TargetPurchasedUnitQuantity == 0)
                        {
                            if (RecurringFrequency.StringToFrequency(cancelItem.Frequency) ==
                                RecurringFrequency.Frequency.Monthly)
                            {
                                await CancelRecurringAddOnItemAsync(
                                    accountID,
                                    cancelItem.SubscriptionAddOnItemID,
                                    context);
                            }
                            else
                            {
                                await CancelOnetimeAddOnItemAsync(
                                    accountID,
                                    cancelItem.SubscriptionAddOnItemID,
                                    context);
                            }
                        }
                        else
                        {
                            await HandlePartialCancelAsync(
                                accountID,
                                cancelItem,
                                context);
                        }
                    }
                }

                processResponse = new ProcessAddOnItemsResponse()
                {
                    AddItems = addItems,
                    CancelItems = cancelItems
                };
            }
            catch (Exception ex) when (ex is not ResponseStatusException)
            {
                Logger.Error($"SubscriptionManager::ProcessAddOnItemsAsync", ex, context);
                throw;
            }

            return processResponse;
        }

        private static SubscriptionAddOnItem CloneAddOnItem(
            SubscriptionAddOnItem source,
            long purchasedUnitQuantity)
        {
            return new SubscriptionAddOnItem()
            {
                SubscriptionAddOnItemID = source.SubscriptionAddOnItemID,
                AddOnMenuItemID = source.AddOnMenuItemID,
                Name = source.Name,
                Frequency = source.Frequency,
                PurchasedUnitQuantity = purchasedUnitQuantity,
                UnitPrice = source.UnitPrice,
                UnitQuantity = source.UnitQuantity,
                ItemType = source.ItemType,
                Type = source.Type,
                OrganizationID = source.OrganizationID,
                PaymentID = source.PaymentID,
                StatusState = source.StatusState
            };
        }
    }
}
